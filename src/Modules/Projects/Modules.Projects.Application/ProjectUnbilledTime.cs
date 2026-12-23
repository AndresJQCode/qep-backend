using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

// Backend for frontend: el motivo de cada decisión discutible va acá, porque desde el servidor no se ve la pantalla que la obligó.
// Spec 2026-12-22 (tarjeta 648).

/// <summary>
/// La vista de horas sin cobrar de todos los proyectos por lo ejecutado, lo que la pantalla «Horas sin cobrar» dibuja. Sin paginar: una fila por
/// persona. <b>Los valores van por moneda</b> (<c>Values</c>) y no como un solo número: los proyectos pueden estar en monedas distintas y sumarlas da una
/// cifra falsa. Una moneda sólo aparece si alguna hora se valoró en ella; las horas que no se valoraron (la persona no tiene rol, o su rol no tiene
/// tarifa en la moneda del proyecto, regla de <c>ProjectRateCard</c>) van en <c>UnpricedMinutes</c> y explican por qué el valor no cubre todos los minutos. Los valores suman
/// cada registro ya redondeado, como la lista de horas y la futura línea del cobro. <c>Totals</c> son los de todo el filtro. <c>NonBillableMinutes</c> va
/// aparte y no suma en <c>Minutes</c> (la pantalla los muestra en su propia columna); una persona que sólo tiene no facturables también sale, con
/// <c>Minutes</c> en 0 y <c>OldestDate</c> en <c>null</c>. <c>ProjectOptions</c> y <c>MemberOptions</c> <b>no dependen de los filtros</b>: son todos los
/// proyectos por lo ejecutado y las personas con algo sin cobrar o apartado; sin ellas, al filtrar por un proyecto el selector perdería los demás. Un
/// filtro sin coincidencias da la vista vacía, nunca 404.
/// </summary>
public sealed record UnbilledTimeDto(
    UnbilledTimeTotalsDto Totals,
    IReadOnlyList<UnbilledTimeRowDto> Items,
    IReadOnlyList<UnbilledTimeOptionDto> ProjectOptions,
    IReadOnlyList<UnbilledTimeOptionDto> MemberOptions);

/// <summary>El total de todo el filtro. <c>Oldest</c> es la hora sin cobrar más vieja, con su persona, proyecto e historia (la pantalla muestra «desde
/// cuándo», quién y dónde); <c>null</c> si no hay ninguna sin cobrar.</summary>
public sealed record UnbilledTimeTotalsDto(
    int Minutes,
    IReadOnlyList<UnbilledTimeValueDto> Values,
    int UnpricedMinutes,
    int NonBillableMinutes,
    UnbilledTimeOldestDto? Oldest);

/// <summary>Una fila por persona. <c>Overdue</c> es que alguna hora sin cobrar tiene fecha igual o anterior al último corte <b>de su proyecto</b>
/// (estrictamente anterior a hoy, con el día de corte de ese proyecto): la pantalla no calcula cortes. <c>OldestDate</c> es sólo de lo sin cobrar. El
/// detalle por tarea sale de <c>GET …/time-entries</c> de cada proyecto de la fila.</summary>
public sealed record UnbilledTimeRowDto(
    Guid MemberId,
    string MemberName,
    IReadOnlyList<UnbilledTimeOptionDto> Projects,
    int Minutes,
    IReadOnlyList<UnbilledTimeValueDto> Values,
    int UnpricedMinutes,
    DateOnly? OldestDate,
    bool Overdue,
    int NonBillableMinutes);

/// <summary>El valor de las horas en una moneda, ya redondeado registro por registro.</summary>
public sealed record UnbilledTimeValueDto(string Currency, decimal Value);

/// <summary>Un proyecto o una persona con su nombre resuelto, para una fila o un selector.</summary>
public sealed record UnbilledTimeOptionDto(Guid Id, string Name);

/// <summary>La hora sin cobrar más vieja: la fecha, quién la trabajó, en qué proyecto y en qué historia (<c>StoryKey</c> HU-n).</summary>
public sealed record UnbilledTimeOldestDto(DateOnly Date, Guid MemberId, string MemberName, Guid ProjectId, Guid StoryId, string StoryKey);

/// <summary>Lo que el compositor necesita de un proyecto por lo ejecutado: su nombre, las tarifas de su equipo, su moneda y el último corte (estrictamente
/// anterior a hoy, con su día de corte).</summary>
public sealed record UnbilledProjectInfo(string Name, ProjectMemberRates Rates, string Currency, DateOnly LastCut);

/// <summary>
/// Arma la vista con lo que dan las consultas agrupadas; no consulta nada. Un grupo vale <c>minutos × conteo</c> y su valor es el de <b>un</b> registro
/// (<see cref="HourValue.Of"/>, redondeado) por el conteo, así el total suma valores redondeados por registro.
/// </summary>
public static class UnbilledTimeComposer
{
    public static UnbilledTimeDto Compose(
        IReadOnlyList<UnbilledTimeGroup> groups,
        OldestUnbilledEntry? oldest,
        IReadOnlyDictionary<Guid, UnbilledProjectInfo> projects,
        IReadOnlyCollection<Guid> optionMemberIds,
        IReadOnlyDictionary<Guid, string> names)
    {
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(optionMemberIds);
        ArgumentNullException.ThrowIfNull(names);

        var rows = groups
            .Where(group => projects.ContainsKey(group.ProjectId))
            .GroupBy(group => group.MemberId)
            .Select(member => RowOf(member.Key, [.. member], projects, names))
            .OrderBy(row => row.MemberName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.MemberId)
            .ToList();

        var totals = new UnbilledTimeTotalsDto(
            rows.Sum(row => row.Minutes),
            MergeValues(rows.SelectMany(row => row.Values)),
            rows.Sum(row => row.UnpricedMinutes),
            rows.Sum(row => row.NonBillableMinutes),
            oldest is null
                ? null
                : new UnbilledTimeOldestDto(
                    oldest.Date,
                    oldest.MemberId,
                    NameOf(names, oldest.MemberId),
                    oldest.ProjectId,
                    oldest.StoryId,
                    ProjectStory.KeyOf(oldest.StoryNumber)));

        return new UnbilledTimeDto(
            totals,
            rows,
            [.. projects.Select(pair => new UnbilledTimeOptionDto(pair.Key, pair.Value.Name))
                .OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase).ThenBy(option => option.Id)],
            [.. optionMemberIds.Distinct().Select(id => new UnbilledTimeOptionDto(id, NameOf(names, id)))
                .OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase).ThenBy(option => option.Id)]);
    }

    private static UnbilledTimeRowDto RowOf(
        Guid memberId,
        IReadOnlyList<UnbilledTimeGroup> groups,
        IReadOnlyDictionary<Guid, UnbilledProjectInfo> projects,
        IReadOnlyDictionary<Guid, string> names)
    {
        var minutes = 0;
        var unpriced = 0;
        var nonBillable = 0;
        var overdue = false;
        DateOnly? oldestDate = null;
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var rowProjects = new Dictionary<Guid, string>();
        foreach (var group in groups)
        {
            var info = projects[group.ProjectId];
            rowProjects[group.ProjectId] = info.Name;
            var total = group.Minutes * group.Count;
            if (!group.Billable)
            {
                nonBillable += total;
                continue;
            }

            minutes += total;
            oldestDate = oldestDate is { } known && known <= group.OldestDate ? known : group.OldestDate;
            overdue |= group.OldestDate <= info.LastCut;
            if (info.Rates.HourlyRateOf(memberId) is { } rate)
            {
                values[info.Currency] = values.GetValueOrDefault(info.Currency) + (HourValue.Of(group.Minutes, rate) * group.Count);
            }
            else
            {
                unpriced += total;
            }
        }

        return new UnbilledTimeRowDto(
            memberId,
            NameOf(names, memberId),
            [.. rowProjects.Select(pair => new UnbilledTimeOptionDto(pair.Key, pair.Value))
                .OrderBy(option => option.Name, StringComparer.OrdinalIgnoreCase).ThenBy(option => option.Id)],
            minutes,
            ValuesOf(values),
            unpriced,
            oldestDate,
            overdue,
            nonBillable);
    }

    private static string NameOf(IReadOnlyDictionary<Guid, string> names, Guid memberId) =>
        names.GetValueOrDefault(memberId) ?? ProjectBoardComposer.NoName;

    private static IReadOnlyList<UnbilledTimeValueDto> ValuesOf(Dictionary<string, decimal> values) =>
        [.. values.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new UnbilledTimeValueDto(pair.Key, pair.Value))];

    private static IReadOnlyList<UnbilledTimeValueDto> MergeValues(IEnumerable<UnbilledTimeValueDto> values) =>
        ValuesOf(values
            .GroupBy(value => value.Currency, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(value => value.Value), StringComparer.Ordinal));
}

public sealed record ListUnbilledTimeQuery(Guid TenantId, Guid? ProjectId, Guid? MemberId, DateOnly? Through) : IQuery<UnbilledTimeDto>;

/// <summary>
/// Las horas sin cobrar de todos los proyectos por lo ejecutado (spec 2026-12-22, tarjeta 648). Pide <c>projects.billing.manage</c>: es dinero. Un
/// proyecto por cotización (<c>Fixed</c>) no entra en nada, tampoco en las opciones. Sin cobrar es lo facturable sin cobro, con un cobro en borrador o
/// con el cobro anulado (B-2); lo confirmado, facturado o pagado queda fuera. Las consultas son constantes, nunca una por fila ni por proyecto: los
/// proyectos, los planes (en lote), los roles, los equipos (en lote), los nombres y tres consultas de horas.
/// </summary>
public sealed class ListUnbilledTimeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock clock,
    IProjectRepository projects,
    ProjectMemberRatesLoader ratesLoader,
    ITimeEntryRepository timeEntries,
    IProjectsMemberDirectory members)
    : IQueryHandler<ListUnbilledTimeQuery, UnbilledTimeDto>
{
    public async Task<UnbilledTimeDto> HandleAsync(ListUnbilledTimeQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var today = (await clock.GetAsync(query.TenantId, cancellationToken)).Today;
        var refs = await projects.ListBillingRefsAsync(query.TenantId, cancellationToken);
        var loaded = await ratesLoader.LoadManyAsync(query.TenantId, refs, cancellationToken);
        var executed = refs
            .Where(project => loaded.TryGetValue(project.Id, out var rates) && rates.BillingMode == ProjectBillingMode.Executed)
            .ToDictionary(
                project => project.Id,
                project => new UnbilledProjectInfo(
                    project.Name,
                    loaded[project.Id].Rates,
                    loaded[project.Id].Currency,
                    BillingCut.LastBefore(today, loaded[project.Id].CutDay)));
        if (executed.Count == 0)
        {
            return UnbilledTimeComposer.Compose([], null, executed, [], new Dictionary<Guid, string>());
        }

        var projectIds = executed.Keys.ToList();
        var filter = new UnbilledTimeFilter(query.ProjectId, query.MemberId, query.Through);
        var groups = await timeEntries.ListUnbilledGroupsAsync(query.TenantId, projectIds, filter, cancellationToken);
        var oldest = await timeEntries.FindOldestUnbilledAsync(query.TenantId, projectIds, filter, cancellationToken);
        var optionMemberIds = await timeEntries.ListMemberIdsWithUnbilledAsync(query.TenantId, projectIds, cancellationToken);
        var memberIds = groups.Select(group => group.MemberId)
            .Concat(optionMemberIds)
            .Concat(oldest is null ? [] : [oldest.MemberId])
            .Distinct()
            .ToList();
        var names = await members.FindNamesAsync(query.TenantId, memberIds, cancellationToken);
        return UnbilledTimeComposer.Compose(groups, oldest, executed, optionMemberIds, names);
    }
}
