using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <summary>
/// La tarifa de cada persona en un proyecto, lista para valorar sus horas (spec 2026-12-22, tarjeta 647): el plan (las tarifas cotizadas y la moneda del
/// proyecto), los roles de la empresa, el equipo guardado en los ajustes y la moneda de la empresa, leídos una sola vez. La regla de la moneda vive en
/// <see cref="ProjectRateCard"/> y <see cref="ProjectMemberRates"/> la aplica a cada persona; esto sólo las arma. <b>Quien lo use tiene que haber comprobado <c>projects.billing.manage</c></b>: sin ese permiso
/// ni el plan ni las tarifas se leen.
/// </summary>
public sealed class ProjectMemberRatesLoader(
    ProjectBillingPlanReader planReader,
    IProjectRoleRepository roles,
    IProjectBillingSettingsRepository settings,
    ITenantDefaultCurrency defaultCurrency)
{
    public Task<LoadedProjectRates> LoadAsync(Guid tenantId, Project project, CancellationToken cancellationToken) =>
        LoadAsync(tenantId, project, currency: null, cancellationToken);

    /// <summary>Con <paramref name="currency"/>, las tarifas se leen en esa moneda y no en la del plan de hoy: un cobro congela la suya, y en un
    /// proyecto en blanco la del plan sigue a la de la empresa. Una cotización no cambia de moneda, así que sus tarifas cotizadas siguen valiendo.</summary>
    public async Task<LoadedProjectRates> LoadAsync(
        Guid tenantId, Project project, string? currency, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        if (currency is not null)
        {
            plan = plan with { Currency = currency };
        }

        var allRoles = await roles.ListAsync(tenantId, cancellationToken);
        var stored = await settings.FindAsync(tenantId, project.Id, cancellationToken);
        var tenantCurrency = await defaultCurrency.GetAsync(tenantId, cancellationToken);
        return Assemble(plan, allRoles, stored, tenantCurrency);
    }

    /// <summary>Las tarifas de varios proyectos con una consulta de planes, una de roles, una de equipos y una de moneda (tarjeta 648): quien valora las
    /// horas de todos los proyectos no llama a <see cref="LoadAsync"/> en un bucle. La regla es la misma, y el plan trae también la forma de cobro y el
    /// día de corte de cada proyecto.</summary>
    public async Task<IReadOnlyDictionary<Guid, LoadedProjectRates>> LoadManyAsync(
        Guid tenantId, IReadOnlyCollection<ProjectBillingRef> projects, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(projects);
        if (projects.Count == 0)
        {
            return new Dictionary<Guid, LoadedProjectRates>();
        }

        var plansOf = await planReader.ReadManyAsync(tenantId, projects, cancellationToken);
        var allRoles = await roles.ListAsync(tenantId, cancellationToken);
        var stored = await settings.ListAsync(tenantId, [.. projects.Select(project => project.Id)], cancellationToken);
        var tenantCurrency = await defaultCurrency.GetAsync(tenantId, cancellationToken);
        // Un proyecto sin plan (dato roto) no está en plansOf: queda fuera y los demás se cargan.
        return projects.Where(project => plansOf.ContainsKey(project.Id)).ToDictionary(
            project => project.Id,
            project => Assemble(plansOf[project.Id], allRoles, stored.GetValueOrDefault(project.Id), tenantCurrency));
    }

    private static LoadedProjectRates Assemble(
        ProjectsBillingPlan plan, IReadOnlyList<ProjectRole> allRoles, ProjectBillingSettings? settings, string tenantCurrency)
    {
        var team = (settings?.Team ?? []).ToDictionary(member => member.MemberId, member => member.RoleId);
        var card = new ProjectRateCard(
            allRoles, plan.RoleRates.ToDictionary(rate => rate.RoleId, rate => rate.HourlyRate), plan.Currency, tenantCurrency);
        return new LoadedProjectRates(
            new ProjectMemberRates(card, team), plan.Currency, plan.BillingMode, BillingCutSchedule.Of(plan.CutDay, settings), card, plan,
            settings);
    }
}

/// <summary>Las tarifas de un proyecto, su moneda (la del plan: la de la cotización, o la de la empresa si es un proyecto en blanco), su forma de cobro
/// y su corte vigente (<see cref="BillingCutSchedule"/>). <c>Card</c>, <c>Plan</c> y <c>Settings</c> son lo que además necesita el borrador de cobro,
/// para no leerlos dos veces.</summary>
public sealed record LoadedProjectRates(
    ProjectMemberRates Rates,
    string Currency,
    ProjectBillingMode BillingMode,
    BillingCutSchedule Cut,
    ProjectRateCard Card,
    ProjectsBillingPlan Plan,
    ProjectBillingSettings? Settings);

/// <summary>Los filtros del listado de horas de un proyecto, ya interpretados. Todos opcionales; <c>From</c> y <c>To</c> son inclusivos.</summary>
public sealed record ProjectTimeEntryFilter(DateOnly? From, DateOnly? To, Guid? MemberId, TimeEntryState? State);

/// <summary>Una fila del listado de horas, con lo que une la consulta: la historia (su número, título y si está fuera del alcance) y el estado del
/// cobro que reclama el registro. El estado del registro se deriva con <see cref="TimeEntryBilling.StateOf"/>.</summary>
public sealed record ProjectTimeEntryRow(
    Guid Id,
    Guid StoryId,
    int StoryNumber,
    string StoryTitle,
    bool StoryOutOfScope,
    Guid MemberId,
    DateOnly Date,
    int Minutes,
    string? Note,
    bool Billable,
    Guid? ChargeId,
    ProjectChargeStatus? ChargeStatus);

/// <summary>Una página de filas y cuántas hay en todo el filtro.</summary>
public sealed record ProjectTimeEntryPage(IReadOnlyList<ProjectTimeEntryRow> Rows, int Total);

public sealed record ListProjectTimeEntriesQuery(
    Guid TenantId, Guid ProjectId, DateOnly? From, DateOnly? To, Guid? MemberId, string? State, int? Page, int? PageSize)
    : IQuery<ProjectTimeEntryPageDto>;

/// <summary>Página y tamaño del listado de horas: valores fuera de rango no son un error, se normalizan (como <c>ApiKeyRequestPaging</c>).</summary>
public static class ProjectTimeEntryPaging
{
    public const int DefaultPageSize = 25;

    public const int MaxPageSize = 100;

    public static int NormalizePage(int? page) => Math.Max(1, page ?? 1);

    public static int NormalizePageSize(int? pageSize) =>
        pageSize is null or < 1 ? DefaultPageSize : Math.Min(pageSize.Value, MaxPageSize);
}

/// <summary>
/// Lo que se puede comprobar sin la base: <c>from</c> no es posterior a <c>to</c> (el 422 marca <c>to</c>) y el <c>state</c>, si viene, es uno de los
/// cuatro nombres. El estado se compara por nombre y no con <c>Enum.TryParse</c>, que aceptaría «1».
/// </summary>
public sealed class ListProjectTimeEntriesValidator : AbstractValidator<ListProjectTimeEntriesQuery>
{
    public ListProjectTimeEntriesValidator()
    {
        RuleFor(query => query.To)
            .Must((query, to) => to is null || query.From is null || query.From <= to)
            .WithMessage("La fecha final no puede ser anterior a la inicial.");
        RuleFor(query => query.State)
            .Must(state => string.IsNullOrWhiteSpace(state) || ProjectTimeEntryStates.TryParse(state, out _))
            .WithMessage($"Usa uno de: {string.Join(", ", Enum.GetNames<TimeEntryState>())}.");
    }
}

/// <summary>El estado de un registro por nombre, sin distinguir mayúsculas.</summary>
internal static class ProjectTimeEntryStates
{
    public static bool TryParse(string? value, out TimeEntryState state)
    {
        var name = Enum.GetNames<TimeEntryState>()
            .FirstOrDefault(candidate => string.Equals(candidate, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        state = name is null ? default : Enum.Parse<TimeEntryState>(name);
        return name is not null;
    }
}

/// <summary>
/// Las horas de un proyecto, con su estado de cobro (spec 2026-12-22, tarjeta 647). Pide <c>projects.read</c>. Orden: permiso (403), validador (422
/// <c>validation.failed</c> en <c>to</c> o <c>state</c>), proyecto 404. El filtro y la página son SQL; los nombres, una sola llamada. <b>Sin
/// <c>projects.billing.manage</c> no se lee el plan ni las tarifas</b>: <c>value</c> y <c>currency</c> viajan en <c>null</c>. Con él, <c>value</c> es
/// <c>null</c> si la persona no tiene rol o su rol no tiene tarifa en la moneda del proyecto (<see cref="ProjectRateCard"/>).
/// </summary>
public sealed class ListProjectTimeEntriesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    IProjectsMemberDirectory members,
    ProjectMemberRatesLoader ratesLoader,
    IValidator<ListProjectTimeEntriesQuery> validator)
    : IQueryHandler<ListProjectTimeEntriesQuery, ProjectTimeEntryPageDto>
{
    public async Task<ProjectTimeEntryPageDto> HandleAsync(ListProjectTimeEntriesQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);
        await validator.ValidateAndThrowAsync(query, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        var page = ProjectTimeEntryPaging.NormalizePage(query.Page);
        var pageSize = ProjectTimeEntryPaging.NormalizePageSize(query.PageSize);
        TimeEntryState? state = ProjectTimeEntryStates.TryParse(query.State, out var parsed) ? parsed : null;

        var found = await timeEntries.ListByProjectAsync(
            query.TenantId, project.Id, new ProjectTimeEntryFilter(query.From, query.To, query.MemberId, state), page, pageSize, cancellationToken);
        var names = await members.FindNamesAsync(
            query.TenantId, found.Rows.Select(row => row.MemberId).Distinct().ToList(), cancellationToken);
        var rates = executionContext.HasPermission(ProjectsPermissions.BillingManage)
            ? await ratesLoader.LoadAsync(query.TenantId, project, cancellationToken)
            : null;

        var items = found.Rows
            .Select(row =>
            {
                var rowState = TimeEntryBilling.StateOf(row.Billable, row.ChargeStatus);
                return new ProjectTimeEntryItemDto(
                    row.Id,
                    row.StoryId,
                    ProjectStory.KeyOf(row.StoryNumber),
                    row.StoryTitle,
                    row.MemberId,
                    names.GetValueOrDefault(row.MemberId) ?? ProjectBoardComposer.NoName,
                    row.Date,
                    row.Minutes,
                    row.Note,
                    row.StoryOutOfScope,
                    rowState.ToString(),
                    rowState is TimeEntryState.InDraft or TimeEntryState.Billed ? row.ChargeId : null,
                    rates?.Rates.ValueOf(row.MemberId, row.Minutes));
            })
            .ToList();
        return new ProjectTimeEntryPageDto(items, found.Total, page, pageSize, rates?.Currency);
    }
}

public sealed record SetTimeEntriesBillableCommand(Guid TenantId, Guid ProjectId, SetTimeEntriesBillableRequest Request) : ICommand<bool>;

/// <summary>Los registros que se aparta o se vuelve a poner, y el valor. <c>Billable</c> es anulable para que su ausencia sea 422
/// <c>validation.failed</c> en <c>billable</c> y no un 400 del binding.</summary>
public sealed record SetTimeEntriesBillableRequest(IReadOnlyList<Guid>? EntryIds, bool? Billable);

/// <summary>De 1 a 500 ids sin un <c>Guid</c> vacío, y <c>billable</c> presente. Los ids repetidos se unifican en el handler, no se rechazan.</summary>
public sealed class SetTimeEntriesBillableValidator : AbstractValidator<SetTimeEntriesBillableRequest>
{
    public const int MaxEntries = 500;

    public SetTimeEntriesBillableValidator()
    {
        RuleFor(request => request.EntryIds)
            .NotNull().WithMessage("Elige al menos un registro.")
            .Must(ids => ids is null || ids.Count is >= 1 and <= MaxEntries)
            .WithMessage($"Elige entre 1 y {MaxEntries} registros.");
        RuleFor(request => request.EntryIds)
            .Must(ids => ids is null || ids.Count > MaxEntries || ids.All(id => id != Guid.Empty))
            .WithMessage("Hay un registro sin identificador.");
        RuleFor(request => request.Billable)
            .NotNull().WithMessage("Indica si se cobra o no.");
    }
}

/// <summary>
/// Aparta horas del cobro o las vuelve a poner (spec 2026-12-22, tarjeta 647). Pide <c>projects.billing.manage</c>. Orden: permiso (403), validador
/// (422), proyecto 404, algún registro que no es de ese proyecto 404 <c>projects.time_entry.not_found</c> y después algún registro cobrado 422
/// <c>projects.time_entry.billed</c>: <b>todo o nada</b>, y el 404 va antes que el 422. Funciona con el proyecto pausado. Un registro que ya tiene el
/// valor pedido no cambia; apartar uno que está en un borrador lo suelta. Sube la <c>Version</c> de cada registro que cambia y deja una auditoría
/// <c>projects.time_entry.updated</c> con el campo <c>billable</c> por registro que cambió, en el mismo guardado. Una carrera con otro cambio del
/// registro da 412 <c>concurrency.conflict</c>. No devuelve cuerpo: la pantalla vuelve a pedir su lista filtrada y paginada.
/// </summary>
public sealed class SetTimeEntriesBillableHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    ITenantClock tenantClock,
    IProjectRepository projects,
    ITimeEntryRepository timeEntries,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<SetTimeEntriesBillableRequest> validator)
    : ICommandHandler<SetTimeEntriesBillableCommand, bool>
{
    private static readonly string[] ChangedFields = ["billable"];

    public async Task<bool> HandleAsync(SetTimeEntriesBillableCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var ids = command.Request.EntryIds!.Distinct().ToList();
        var entries = await timeEntries.ListByIdsAsync(command.TenantId, project.Id, ids, cancellationToken);
        var found = entries.Select(entry => entry.Id).ToHashSet();
        if (ids.Any(id => !found.Contains(id)))
        {
            throw ProjectsNotFound.TimeEntry(ids.First(id => !found.Contains(id)));
        }

        var claims = entries.Where(entry => entry.ChargeId is not null).Select(entry => entry.ChargeId!.Value).Distinct().ToList();
        var statuses = await timeEntries.FindChargeStatusesAsync(command.TenantId, claims, cancellationToken);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var billable = command.Request.Billable!.Value;

        // El agregado dice 422 billed ante el primer cobrado; como nada se guarda hasta el final, lo ya cambiado en memoria se descarta: todo o nada.
        var changed = new List<TimeEntry>();
        foreach (var entry in entries)
        {
            ProjectChargeStatus? status = entry.ChargeId is { } chargeId && statuses.TryGetValue(chargeId, out var known) ? known : null;
            if (project.SetTimeEntryBillable(entry, billable, status, now))
            {
                changed.Add(entry);
            }
        }

        if (changed.Count == 0)
        {
            return true;
        }

        foreach (var entry in changed)
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.TimeEntryUpdated,
                ProjectsAuditActions.Resources.TimeEntry,
                entry.Id.ToString(),
                "success",
                ChangedFields,
                now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
}
