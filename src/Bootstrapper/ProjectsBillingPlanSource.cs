using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Projects.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using ProjectTaxedBase = Modules.Projects.Domain.ProjectTaxedBase;
using ProjectsBillingMode = Modules.Projects.Domain.ProjectBillingMode;
using ProjectsMilestoneTrigger = Modules.Projects.Domain.ProjectMilestoneTrigger;
using QuotationsBillingMode = Modules.Quotations.Domain.ProjectBillingMode;
using QuotationsMilestoneTrigger = Modules.Quotations.Domain.ProjectMilestoneTrigger;

namespace Bootstrapper;

/// <summary>
/// El plan de cobro congelado de una cotización de proyecto, visto desde Projects (spec 2026-12-22, tarjeta 631). Vive acá y no en ninguno
/// de los dos módulos, mismo criterio que <see cref="ProjectsCustomerLookup"/>: Projects no referencia Quotations y el composition root
/// es el único lugar donde ese cruce es legítimo. Es una proyección tipada de <c>QuotationsDbContext</c> (LINQ sobre el modelo, no SQL por
/// nombre de columna: si se renombra una propiedad del modelo, no compila) y sin rastreo.
///
/// <b>No calcula montos.</b> El de una fase opcional agregada después (tarjeta 670) lo calcula la cotización
/// (<c>Quotation.PendingOptionalPhaseAmount</c>). Los hitos y el soporte salen de <c>ProjectApproval</c>, que <c>Quotation.ApproveProject</c> congeló al aprobar;
/// nunca de <c>ProjectPricing.Milestones</c> ni de <c>ProjectMilestoneAllocation.Allocate</c>, que no garantizan lo congelado. De
/// <c>ProjectPricing</c> sólo sale la forma de cobro, si se exige el anticipo (tarjeta 638) y las tarifas por rol que el líder congeló (tarjeta 645),
/// que la aprobación no guarda. No carga las
/// líneas ni las partes de la cotización.
/// </summary>
internal sealed partial class ProjectsBillingPlanSource(QuotationsDbContext quotations, ILogger<ProjectsBillingPlanSource> logger)
    : IProjectsBillingPlanSource
{
    public async Task<ProjectsBillingPlan?> FindAsync(Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var id = new QuotationId(quotationId);
        var row = await quotations.Quotations.AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && quotation.Id == id && quotation.DeletedAt == null)
            .Select(quotation => new Row(quotation.Id, quotation.Currency, quotation.ProjectPricing, quotation.ProjectApproval, quotation.BillingAccount))
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : PlanOf(row);
    }

    // El mismo mapeo que FindAsync, en una sola consulta: la lista de proyectos lo necesita por fila sin una consulta por fila. Una cotización
    // ilegible (tarjeta 720) se omite y se registra, para que no deje sin plan a las demás; FindAsync, la de un solo proyecto, sigue lanzando.
    public async Task<IReadOnlyDictionary<Guid, ProjectsBillingPlan>> FindManyAsync(
        Guid tenantId, IReadOnlyCollection<Guid> quotationIds, CancellationToken cancellationToken)
    {
        var ids = quotationIds.Select(quotationId => new QuotationId(quotationId)).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return new Dictionary<Guid, ProjectsBillingPlan>();
        }

        var rows = await RowsOfAsync(tenantId, ids, cancellationToken);
        var plans = new Dictionary<Guid, ProjectsBillingPlan>();
        foreach (var row in rows)
        {
            try
            {
                if (PlanOf(row) is { } plan)
                {
                    plans[row.Id.Value] = plan;
                }
            }
            // PlanOf es puro, en memoria: lo que lance es un dato de esa cotización (un valor sin traducción), no una falla de la base.
            catch (Exception exception)
            {
                LogUnreadablePlan(logger, row.Id.Value, exception.GetType().Name);
            }
        }

        return plans;
    }

    // La cotización entera sin rastreo: el monto lo calcula su método, con el plan, el precio y la regla de IVA congelados. No se escribe.
    public async Task<ProjectsBillingAmounts?> FindOptionalPhaseAsync(
        Guid tenantId, Guid quotationId, Guid phaseId, CancellationToken cancellationToken)
    {
        var id = new QuotationId(quotationId);
        var quotation = await quotations.Quotations.AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.TenantId == tenantId && candidate.Id == id && candidate.DeletedAt == null, cancellationToken);
        return quotation?.PendingOptionalPhaseAmount(phaseId) is { } amount
            ? AmountsOf(amount.Base, amount.TaxableBase, amount.ExemptBase, amount.TaxAmount, amount.TaxedBases)
            : null;
    }

    // Sólo el plan, sin sumar ni elegir: cada ítem con su fase (nula en los sueltos) y su valor guardado.
    public async Task<IReadOnlyList<ProjectsQuotedItemValue>?> ListItemValuesAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var id = new QuotationId(quotationId);
        var plan = await quotations.Quotations.AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && quotation.Id == id && quotation.DeletedAt == null)
            .Select(quotation => quotation.ProjectPlan)
            .SingleOrDefaultAsync(cancellationToken);
        if (plan is null)
        {
            return null;
        }

        return plan.Scope.Phases
            .SelectMany(phase => phase.Items.Select(item => new ProjectsQuotedItemValue(phase.Id, item.Value)))
            .Concat(plan.Scope.Items.Select(item => new ProjectsQuotedItemValue(null, item.Value)))
            .ToList();
    }

    // La cotización entera sin rastreo: su método proyecta el plan con el precio y la regla de IVA congelados. No se escribe.
    public async Task<IReadOnlyList<ProjectsQuotedServiceValue>?> ListServiceValuesAsync(
        Guid tenantId, Guid quotationId, CancellationToken cancellationToken)
    {
        var id = new QuotationId(quotationId);
        var quotation = await quotations.Quotations.AsNoTracking()
            .SingleOrDefaultAsync(
                candidate => candidate.TenantId == tenantId && candidate.Id == id && candidate.DeletedAt == null, cancellationToken);
        return quotation?.ProjectServiceValues()?
            .Select(value => new ProjectsQuotedServiceValue(
                value.PhaseId, value.InOptionalPhase, value.IsSupport, value.ServiceTypeId, value.Name, value.VariantId, value.IsService,
                value.TaxPercentage, value.Value))
            .ToList();
    }

    // Un jsonb que no se puede leer (un nombre de enum desconocido) tumba la consulta entera al materializar: sólo entonces se relee una por
    // una, para omitir la rota. Una falla de base o de conexión y una cancelación no son un dato roto: suben.
    private async Task<IReadOnlyList<Row>> RowsOfAsync(Guid tenantId, QuotationId[] ids, CancellationToken cancellationToken)
    {
        try
        {
            return await QueryAsync(tenantId, ids, cancellationToken);
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            var rows = new List<Row>();
            foreach (var id in ids)
            {
                try
                {
                    rows.AddRange(await QueryAsync(tenantId, [id], cancellationToken));
                }
                catch (Exception single) when (IsUnreadable(single))
                {
                    LogUnreadablePlan(logger, id.Value, single.GetBaseException().GetType().Name);
                }
            }

            return rows;
        }
    }

    private Task<List<Row>> QueryAsync(Guid tenantId, QuotationId[] ids, CancellationToken cancellationToken) =>
        quotations.Quotations.AsNoTracking()
            .Where(quotation => quotation.TenantId == tenantId && ids.Contains(quotation.Id) && quotation.DeletedAt == null)
            .Select(quotation => new Row(quotation.Id, quotation.Currency, quotation.ProjectPricing, quotation.ProjectApproval, quotation.BillingAccount))
            .ToListAsync(cancellationToken);

    private static bool IsUnreadable(Exception exception) => exception is JsonException || exception.GetBaseException() is JsonException;

    // Sin nombres, montos ni el mensaje de la excepción, que puede traer el dato.
    [LoggerMessage(Level = LogLevel.Error, Message = "The frozen billing plan of quotation {QuotationId} cannot be read ({ExceptionType}); it is left out.")]
    private static partial void LogUnreadablePlan(ILogger logger, Guid quotationId, string exceptionType);

    // Sin precio ni aprobación no hay plan: null, como FindAsync.
    private static ProjectsBillingPlan? PlanOf(Row row)
    {
        if (row is not { Pricing: { } pricing, Approval: { } approval })
        {
            return null;
        }

        return new ProjectsBillingPlan(
            ModeOf(pricing.BillingMode),
            row.Currency,
            pricing.AdvanceRequired,
            approval.Milestones.Select(MilestoneOf).ToList(),
            approval.Support is null
                ? null
                : AmountsOf(
                    approval.Support.Base, approval.Support.TaxableBase, approval.Support.ExemptBase, approval.Support.TaxAmount,
                    approval.Support.TaxedBases),
            // Una tarifa congelada por rol para todo el alcance (tarjeta 645): ya viene en pricing, que esta consulta ya carga.
            pricing.Rates.Select(rate => new ProjectsQuotedRate(rate.RoleId, rate.HourlyRate)).ToList(),
            pricing.CutDay,
            IssuerOf(row.Account));
    }

    private static ProjectsBillingIssuer? IssuerOf(QuotationBillingAccount? account) =>
        account is null
            ? null
            : new ProjectsBillingIssuer(
                account.CompanyId, account.BankName, account.AccountNumber, account.Currency, account.Country, account.ChargesVat);

    // Por nombre, nunca por número. Un valor nuevo en el enum de Quotations cae en el último brazo y lanza en ejecución (no en compilación): hay que traducirlo aquí.
    private static ProjectsBillingMode ModeOf(QuotationsBillingMode mode) => mode switch
    {
        QuotationsBillingMode.Fixed => ProjectsBillingMode.Fixed,
        QuotationsBillingMode.Executed => ProjectsBillingMode.Executed,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown billing mode."),
    };

    // Por nombre, nunca por ToString, Enum.Parse ni número. Un renombre en Quotations no compila hasta que se ajuste aquí (y el JSON no cambia);
    // un valor nuevo cae en el último brazo y lanza en ejecución: no se inventa un disparador. Internal para probarlo sin base de datos.
    internal static ProjectsMilestoneTrigger TriggerOf(QuotationsMilestoneTrigger trigger) => trigger switch
    {
        QuotationsMilestoneTrigger.Approval => ProjectsMilestoneTrigger.Approval,
        QuotationsMilestoneTrigger.PhaseDelivery => ProjectsMilestoneTrigger.PhaseDelivery,
        QuotationsMilestoneTrigger.Closing => ProjectsMilestoneTrigger.Closing,
        QuotationsMilestoneTrigger.Date => ProjectsMilestoneTrigger.Date,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger), trigger, "Unknown milestone trigger."),
    };

    private static ProjectsBillingMilestone MilestoneOf(ProjectApprovedMilestone milestone) => new(
        milestone.Id,
        milestone.Name,
        TriggerOf(milestone.Trigger),
        milestone.PhaseId,
        milestone.Date,
        milestone.Unit == ProjectMilestoneUnit.Percent ? milestone.Amount : null,
        AmountsOf(milestone.Base, milestone.TaxableBase, milestone.ExemptBase, milestone.TaxAmount, milestone.TaxedBases));

    private static ProjectsBillingAmounts AmountsOf(
        decimal amount, decimal taxableBase, decimal exemptBase, decimal taxAmount, IReadOnlyList<ProjectRateBase>? taxedBases) =>
        new(amount, taxableBase, exemptBase, taxAmount,
            taxedBases is null ? null : [.. taxedBases.Select(value => new ProjectTaxedBase(value.TaxPercentage, value.Base))]);

    private sealed record Row(
        QuotationId Id, string Currency, ProjectPricing? Pricing, ProjectApproval? Approval, QuotationBillingAccount? Account);
}
