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
/// suman a <c>revenue</c>: sumarlos daría una cifra falsa y callarlos escondería un cobro.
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
    IReadOnlyList<MemberProfitabilityDto> ByMember);

public sealed record CurrencyRevenueDto(string Currency, decimal Value);

/// <summary>La fila de una fase; <c>epicId</c> y <c>name</c> son <c>null</c> en la suelta. <c>status</c> viaja por nombre
/// (<c>NotStarted</c>, <c>InProgress</c>, <c>Done</c>). <c>margin</c> sólo con la fase hecha, con valor y sin minutos sin costo: mostrarlo así
/// los contaría como costo cero.</summary>
public sealed record PhaseProfitabilityDto(
    Guid? EpicId,
    string? Name,
    int Minutes,
    int? EstimatedMinutes,
    decimal? Value,
    decimal Cost,
    decimal? Margin,
    string Status,
    int MinutesWithoutCost);

/// <summary>Lo fuera del alcance, sin margen ni estado: no hay contra qué compararlo y su cobro ya sale del plan de cobro.</summary>
public sealed record OutOfScopeProfitabilityDto(int Minutes, decimal? Value, decimal Cost, int MinutesWithoutCost);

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
                phase.MinutesWithoutCost))],
            new OutOfScopeProfitabilityDto(
                result.OutOfScope.Minutes, result.OutOfScope.Value, result.OutOfScope.Cost, result.OutOfScope.MinutesWithoutCost),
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
                .ThenBy(member => member.MemberId)]);
}
