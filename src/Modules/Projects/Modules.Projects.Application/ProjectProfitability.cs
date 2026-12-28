using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectProfitabilityQuery(Guid TenantId, Guid Id) : IQuery<ProjectProfitabilityDto>;

/// <summary>
/// La rentabilidad de un proyecto (spec 2026-12-23, tarjeta 673): es una respuesta propia porque la pantalla no la puede armar (necesita costos,
/// cobros y el precio cotizado). Todos los montos van antes de IVA y en <c>currency</c>, la del proyecto. <c>minutes</c>, <c>cost</c> y
/// <c>minutesWithoutCost</c> cuadran exactamente por <c>byPhase</c> más <c>outOfScope</c> y por <c>byMember</c>. Los márgenes <b>no</b> cuadran
/// entre sí y no deben: el total compara lo cobrado, la fase su valor y la persona su tarifa; no los «corrijas». Con <c>minutesWithoutCost</c> mayor
/// que 0 el costo está incompleto y la pantalla lo avisa. <c>otherCurrencyRevenue</c> (casi siempre vacío) son cobros en otra moneda que no se
/// suman a <c>revenue</c>: sumarlos daría una cifra falsa y callarlos escondería un cobro. <c>revenueCharges</c> nombra los cobros que sí forman
/// <c>revenue</c> (su <c>value</c> suma esa cifra) para que la pantalla no repita qué estados y qué moneda suman.
/// </summary>
public sealed record ProjectProfitabilityDto(
    string Currency,
    decimal? Agreed,
    decimal Revenue,
    decimal Cost,
    decimal Margin,
    decimal? MarginPercent,
    int Minutes,
    int MinutesWithoutCost,
    IReadOnlyList<CurrencyRevenueDto> OtherCurrencyRevenue,
    IReadOnlyList<PhaseProfitabilityDto> ByPhase,
    OutOfScopeProfitabilityDto OutOfScope,
    IReadOnlyList<MemberProfitabilityDto> ByMember,
    IReadOnlyList<RevenueChargeDto> RevenueCharges,
    MemberTotalsDto ByMemberTotals);

public sealed record CurrencyRevenueDto(string Currency, decimal Value);

/// <summary>Un cobro de los que suman en <c>revenue</c>, por número. <c>value</c> va antes de IVA; <c>kind</c> viaja por nombre
/// (<c>Milestone</c>, <c>Support</c>, <c>Executed</c>, <c>OutOfScope</c>). El texto que une los conceptos lo arma la pantalla.</summary>
public sealed record RevenueChargeDto(Guid ChargeId, long Number, string Kind, string Concept, decimal Value);

/// <summary>Los totales de <c>byMember</c>. Viajan porque cuándo un total queda incompleto (<c>null</c> si alguna fila no tiene el dato) es una
/// regla, no una suma. Su <c>margin</c> compara la tarifa con el costo y <b>no</b> es el del proyecto; los minutos y el costo ya están en la raíz.
/// </summary>
public sealed record MemberTotalsDto(decimal? ValueAtRate, decimal? Margin);

/// <summary>La fila de una fase; <c>epicId</c> y <c>name</c> son <c>null</c> en la suelta. <c>status</c> viaja por nombre
/// (<c>NotStarted</c>, <c>InProgress</c>, <c>Done</c>, <c>Delivered</c>). <c>margin</c> sólo con la fase hecha o entregada, con valor y sin minutos sin costo: mostrarlo así
/// los contaría como costo cero. <c>marginPercent</c> (<c>margin</c> sobre <c>value</c>; <c>null</c> sin margen o con valor 0) viaja calculado para
/// que lleve el mismo redondeo y los mismos nulos que el de la raíz. <c>minutesOverEstimate</c> (0 si no lo supera, <c>null</c> sin estimado) viaja
/// porque la pantalla lo escribe como texto y qué horas cuentan lo decide el backend.</summary>
public sealed record PhaseProfitabilityDto(
    Guid? EpicId,
    string? Name,
    int Minutes,
    int? EstimatedMinutes,
    decimal? Value,
    decimal Cost,
    decimal? Margin,
    string Status,
    int MinutesWithoutCost,
    decimal? MarginPercent,
    int? MinutesOverEstimate);

/// <summary>Lo fuera del alcance, sin margen: no hay contra qué compararlo. <c>chargeStatus</c> es el de su cobro no anulado más reciente, por
/// nombre (<c>Draft</c>, <c>Confirmed</c>, <c>Invoiced</c>, <c>Paid</c>), o <c>null</c>: evita que la pantalla pida el plan de cobro y elija entre
/// varios.</summary>
public sealed record OutOfScopeProfitabilityDto(
    int Minutes, decimal? Value, decimal Cost, int MinutesWithoutCost, string? ChargeStatus);

/// <summary>Las horas de una persona. <c>valueAtRate</c> son todas sus horas por la tarifa de su rol, no lo facturado.</summary>
public sealed record MemberProfitabilityDto(
    Guid MemberId,
    string Name,
    string? RoleName,
    int Minutes,
    decimal? ValueAtRate,
    decimal Cost,
    decimal? Margin,
    int MinutesWithoutCost);

/// <summary>
/// Pide <c>projects.billing.manage</c>. Orden: permiso (403), las horas (antes que el proyecto, para que toda historia con tiempo ya exista al
/// cargarlo), el proyecto (404), las tarifas, los costos y los cobros, y sólo por cotización los valores de los ítems. Una consulta por cosa, nunca
/// una por persona o fase. Sólo arma: el cálculo está en <see cref="ProjectProfitabilityCalculator"/>.
/// </summary>
public sealed class GetProjectProfitabilityHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    ProjectMemberRatesLoader ratesLoader,
    ProjectBillingPlanReader planReader,
    IProjectRoleCostRepository roleCosts,
    IProjectChargeRepository charges,
    IProjectsMemberDirectory members)
    : IQueryHandler<GetProjectProfitabilityQuery, ProjectProfitabilityDto>
{
    public async Task<ProjectProfitabilityDto> HandleAsync(GetProjectProfitabilityQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var hours = await timeEntries.ListCostedAsync(query.TenantId, query.Id, cancellationToken);
        var project = await projects.FindAsync(query.TenantId, query.Id, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.Id);
        var loaded = await ratesLoader.LoadAsync(query.TenantId, project, cancellationToken);
        var costs = await roleCosts.ListAsync(query.TenantId, cancellationToken);
        var projectCharges = await charges.ListByProjectAsync(query.TenantId, project.Id, cancellationToken);
        var quoted = loaded.BillingMode == ProjectBillingMode.Fixed;
        var quotedValues = quoted
            ? ProjectProfitabilityCalculator.ValuesByPhase(
                (await planReader.ListItemValuesAsync(query.TenantId, project, cancellationToken))
                    .Select(item => (item.PhaseId, item.Value)))
            : null;
        var plan = loaded.Plan;
        var agreed = quoted
            ? ProjectChargeTotals.Agreed(plan.Milestones.Select(milestone => milestone.Amounts.Base), plan.Support?.Base)
            : (decimal?)null;

        var result = ProjectProfitabilityCalculator.Compute(
            project, loaded.Currency, agreed, projectCharges, hours, loaded.Rates, new ProjectRoleCosts(costs), quotedValues);
        var names = await members.FindNamesAsync(
            query.TenantId, result.Members.Select(member => member.MemberId).ToList(), cancellationToken);
        return ToDto(result, names);
    }

    private static ProjectProfitabilityDto ToDto(ProjectProfitability result, IReadOnlyDictionary<Guid, string> names) =>
        new(
            result.Currency,
            result.Agreed,
            result.Revenue,
            result.Cost,
            result.Margin,
            result.MarginPercent,
            result.Minutes,
            result.MinutesWithoutCost,
            [.. result.OtherCurrencyRevenue.Select(row => new CurrencyRevenueDto(row.Currency, row.Value))],
            [.. result.Phases.Select(phase => new PhaseProfitabilityDto(
                phase.EpicId, phase.Name, phase.Minutes, phase.EstimatedMinutes, phase.Value, phase.Cost, phase.Margin, phase.Status.ToString(),
                phase.MinutesWithoutCost, phase.MarginPercent, phase.MinutesOverEstimate))],
            new OutOfScopeProfitabilityDto(
                result.OutOfScope.Minutes, result.OutOfScope.Value, result.OutOfScope.Cost, result.OutOfScope.MinutesWithoutCost,
                result.OutOfScope.ChargeStatus?.ToString()),
            [.. result.Members
                .Select(member => new MemberProfitabilityDto(
                    member.MemberId,
                    names.GetValueOrDefault(member.MemberId, ProjectBoardComposer.NoName),
                    member.RoleName,
                    member.Minutes,
                    member.ValueAtRate,
                    member.Cost,
                    member.Margin,
                    member.MinutesWithoutCost))
                .OrderBy(member => member.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(member => member.MemberId)],
            [.. result.RevenueCharges.Select(charge => new RevenueChargeDto(
                charge.ChargeId, charge.Number, charge.Kind.ToString(), charge.Concept, charge.Value))],
            new MemberTotalsDto(result.MemberTotals.ValueAtRate, result.MemberTotals.Margin));
}
