using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectTeamQuery(Guid TenantId, Guid ProjectId) : IQuery<ProjectTeamDto>;

/// <summary>
/// La forma del cuerpo de <c>PUT …/team</c> (spec 2026-12-22, tarjeta 645). Valida el cuerpo y no el comando para que la ruta del error sea
/// <c>Members[i].Campo</c>. Sólo mira lo que cualquiera puede comprobar sin la base: <c>members</c> presente (vacío vale), cada fila con persona,
/// la persona sin repetir (el 422 marca la fila repetida, no la primera, en una sola pasada) y un <c>roleId</c> que, si viene, no sea vacío.
/// <c>roleId</c> <c>null</c> es «sin rol». La lista tiene tope (<see cref="ProjectBillingSettings.MaxTeamMembers"/>): con más sale un solo
/// error en <c>Members</c> y no se mira ninguna fila (hallazgo de seguridad de la revisión). Quién puede estar en el equipo y qué roles valen lo decide el handler: depende de la empresa y del proyecto.
/// </summary>
public sealed class ReplaceProjectTeamValidator : AbstractValidator<ReplaceProjectTeamRequest>
{
    public ReplaceProjectTeamValidator()
    {
        RuleFor(request => request.Members).NotNull();

        // El tope se evalúa antes de recorrer filas: con más de MaxTeamMembers sale un solo error y ninguna regla por fila corre.
        RuleFor(request => request.Members)
            .Must(members => members is null || members.Count <= ProjectBillingSettings.MaxTeamMembers)
            .WithMessage($"Puedes guardar hasta {ProjectBillingSettings.MaxTeamMembers} personas en el equipo.");

        RuleForEach(request => request.Members)
            .NotNull()
            .ChildRules(row =>
            {
                row.RuleFor(item => item!.MemberId)
                    .NotNull()
                    .NotEqual(Guid.Empty);
                row.RuleFor(item => item!.RoleId)
                    .NotEqual(Guid.Empty);
            })
            .When(WithinTheLimit);

        // Una sola pasada: la primera fila de cada persona vale; las siguientes se marcan con su propia fila.
        RuleFor(request => request.Members)
            .Custom((members, context) =>
            {
                if (members is null)
                {
                    return;
                }

                var seen = new HashSet<Guid>();
                for (var index = 0; index < members.Count; index++)
                {
                    if (members[index]?.MemberId is { } memberId && memberId != Guid.Empty && !seen.Add(memberId))
                    {
                        context.AddFailure($"Members[{index}].MemberId", "Esta persona ya está en la lista.");
                    }
                }
            })
            .When(WithinTheLimit);
    }

    private static bool WithinTheLimit(ReplaceProjectTeamRequest request) =>
        request.Members is null || request.Members.Count <= ProjectBillingSettings.MaxTeamMembers;
}

/// <summary>
/// El equipo de un proyecto con la tarifa de cada rol (spec 2026-12-22, tarjeta 645). Pide <c>projects.read</c>; las tarifas sólo viajan con
/// <c>projects.billing.manage</c> (lo decide <see cref="ProjectTeamComposer"/>). Orden: permiso en esa empresa (403), proyecto 404 y la
/// respuesta. Sin fila de ajustes el equipo guardado está vacío y la versión es 0.
/// </summary>
public sealed class GetProjectTeamHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settings,
    ProjectTeamComposer composer)
    : IQueryHandler<GetProjectTeamQuery, ProjectTeamDto>
{
    public async Task<ProjectTeamDto> HandleAsync(GetProjectTeamQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        var stored = await settings.FindAsync(query.TenantId, project.Id, cancellationToken);
        return await composer.ComposeAsync(query.TenantId, project, stored, cancellationToken);
    }
}

/// <summary>
/// Arma la respuesta del equipo, un solo sitio para el <c>GET</c> y el <c>PUT</c> (spec 2026-12-22, tarjeta 645). Sale quien tiene rol guardado
/// y quien registró tiempo en el proyecto, con una consulta de roles, una de plan, una de personas con tiempo y una de nombres para todo el
/// equipo, nunca una por persona. La tarifa la decide <see cref="ProjectRateCard"/> con las tarifas congeladas del plan
/// (<see cref="ProjectsBillingPlan.RoleRates"/>; un proyecto en blanco no trae ninguna). <b>La tarifa se oculta acá</b>, no en el endpoint: sólo
/// con <c>projects.billing.manage</c> sale una cifra, aunque se tenga <c>projects.manage</c> (no se reutiliza
/// <see cref="ProjectsAuthorization.CanSeeRates"/>, que es el permiso de configurar roles).
/// </summary>
public sealed class ProjectTeamComposer(
    IExecutionContext executionContext,
    ProjectBillingPlanReader planReader,
    IProjectRoleRepository roles,
    ITimeEntryRepository timeEntries,
    IProjectsMemberDirectory members,
    ITenantDefaultCurrency tenantDefaultCurrency)
{
    public async Task<ProjectTeamDto> ComposeAsync(
        Guid tenantId, Project project, ProjectBillingSettings? settings, CancellationToken cancellationToken) =>
        await ComposeAsync(await LoadAsync(tenantId, project, cancellationToken), settings, cancellationToken);

    /// <summary>Los tres datos que el <c>PUT</c> usa para validar y para responder, leídos una sola vez: las tarifas (plan y roles) y las personas
    /// con tiempo en el proyecto.</summary>
    internal async Task<ProjectTeamFacts> LoadAsync(Guid tenantId, Project project, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);

        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        var card = new ProjectRateCard(
            await roles.ListAsync(tenantId, cancellationToken),
            plan.RoleRates.ToDictionary(rate => rate.RoleId, rate => rate.HourlyRate),
            plan.Currency,
            await tenantDefaultCurrency.GetAsync(tenantId, cancellationToken));
        var withTime = await timeEntries.ListMemberIdsByProjectAsync(tenantId, project.Id, cancellationToken);
        return new ProjectTeamFacts(tenantId, card, withTime.ToHashSet());
    }

    internal async Task<ProjectTeamDto> ComposeAsync(
        ProjectTeamFacts facts, ProjectBillingSettings? settings, CancellationToken cancellationToken)
    {
        var card = facts.Card;
        var assigned = (settings?.Team ?? []).ToDictionary(member => member.MemberId, member => member.RoleId);
        var memberIds = assigned.Keys.Union(facts.MembersWithTime).ToList();
        var names = await members.FindNamesAsync(facts.TenantId, memberIds, cancellationToken);

        var canSeeRates = executionContext.HasPermission(ProjectsPermissions.BillingManage);
        var rows = memberIds
            .Select(memberId =>
            {
                var view = assigned.TryGetValue(memberId, out var roleId) ? card.Find(roleId) : null;
                return new ProjectTeamMemberDto(
                    memberId,
                    names.GetValueOrDefault(memberId) ?? ProjectBoardComposer.NoName,
                    view is null ? null : roleId,
                    view?.Name,
                    canSeeRates ? view?.HourlyRate : null,
                    view?.Source.ToString());
            })
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.MemberId)
            .ToList();

        return new ProjectTeamDto(rows, settings?.Version ?? 0);
    }
}

/// <summary>Lo que se lee una sola vez por petición del equipo: la tarifa de cada rol (<see cref="ProjectRateCard"/>) y quiénes registraron
/// tiempo en el proyecto.</summary>
internal sealed record ProjectTeamFacts(Guid TenantId, ProjectRateCard Card, IReadOnlySet<Guid> MembersWithTime);

public sealed record ReplaceProjectTeamCommand(Guid TenantId, Guid ProjectId, long ExpectedVersion, ReplaceProjectTeamRequest Request)
    : ICommand<ProjectTeamDto>;

/// <summary>
/// Reemplaza el equipo de un proyecto con la lista del cuerpo (spec 2026-12-22, tarjeta 645). Orden: permiso de cobros en esa empresa (403),
/// validador (422 <c>validation.failed</c>), proyecto 404, versión distinta de la de los ajustes 412, personas (422
/// <c>member_not_eligible</c>, todas las filas malas) y roles (422 <c>role_invalid</c>, todas las filas malas). Sin cambios no hay auditoría,
/// guardado ni versión nueva; con cambios, la auditoría y los datos van en el mismo <c>SaveChanges</c> y la versión sube una vez. No pide ni
/// sube la versión del proyecto: guardar el equipo no choca con quien mueve historias, y se puede con el proyecto pausado. En el primer
/// guardado dos a la vez las separan las llaves primarias de las tablas (<c>ProjectsUnitOfWork</c> las traduce a 412). Responde con el
/// equipo recompuesto por <see cref="ProjectTeamComposer"/>, el mismo del <c>GET</c>.
/// </summary>
public sealed class ReplaceProjectTeamHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRepository projects,
    IProjectBillingSettingsRepository settingsRepository,
    IProjectsMemberDirectory members,
    ProjectTeamComposer composer,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ReplaceProjectTeamRequest> validator)
    : ICommandHandler<ReplaceProjectTeamCommand, ProjectTeamDto>
{
    // Los nombres de los campos que cambian, nunca tarifas ni nombres.
    private static readonly string[] ChangedFields = ["team"];

    private static readonly string[] NotEligibleMessage = ["Elige a alguien que pueda trabajar en proyectos."];

    private static readonly string[] InvalidRoleMessage = ["Elige un rol de la lista."];

    public async Task<ProjectTeamDto> HandleAsync(ReplaceProjectTeamCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var project = await projects.FindAsync(command.TenantId, command.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(command.ProjectId);
        var settings = await settingsRepository.FindAsync(command.TenantId, project.Id, cancellationToken);
        if ((settings?.Version ?? 0) != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The project team changed after it was loaded.");
        }

        // El validador ya garantizó que la lista y sus filas no son nulas y que cada fila trae persona.
        var rows = command.Request.Members!.Select(row => row!).ToList();
        var held = (settings?.Team ?? []).ToDictionary(member => member.MemberId, member => member.RoleId);

        // El plan, los roles y las personas con tiempo se leen una vez y sirven a la validación y a la respuesta.
        var facts = await composer.LoadAsync(command.TenantId, project, cancellationToken);
        await EnsureMembersCanBeOnTheTeamAsync(facts, held.Keys, rows, cancellationToken);
        EnsureRolesAreValid(facts.Card, held, rows);

        var now = clock.UtcNow;
        var isNew = settings is null;
        settings ??= ProjectBillingSettings.Create(command.TenantId, project.Id, now);
        var wanted = rows
            .Where(row => row.RoleId is not null)
            .Select(row => new ProjectTeamAssignment(row.MemberId!.Value, row.RoleId!.Value))
            .ToList();
        if (settings.ReplaceTeam(wanted, now))
        {
            if (isNew)
            {
                settingsRepository.Add(settings);
            }

            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.TeamReplaced,
                ProjectsAuditActions.Resources.Project,
                project.Id.ToString(),
                "success",
                ChangedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(facts, settings, cancellationToken);
    }

    /// <summary>Puede estar quien trabaja en proyectos, quien ya está en el equipo y quien registró tiempo aquí: las dos últimas evitan que un
    /// equipo quede imposible de guardar cuando alguien se va o pierde el permiso, porque sus horas todavía hay que valorarlas. Una sola consulta
    /// de personas del directorio, y sólo si alguna fila no se resolvió con lo que ya se sabe.</summary>
    private async Task EnsureMembersCanBeOnTheTeamAsync(
        ProjectTeamFacts facts,
        IReadOnlyCollection<Guid> onTheTeam,
        IReadOnlyList<ProjectTeamMemberRequest> rows,
        CancellationToken cancellationToken)
    {
        var known = onTheTeam.ToHashSet();
        known.UnionWith(facts.MembersWithTime);
        if (rows.Any(row => !known.Contains(row.MemberId!.Value)))
        {
            known.UnionWith((await members.ListEligibleAsync(facts.TenantId, cancellationToken)).Select(member => member.MemberId));
        }

        ThrowIfAnyRowIsBad(
            rows,
            row => !known.Contains(row.MemberId!.Value),
            "MemberId",
            ProjectsErrorCodes.TeamMemberNotEligible,
            "Every member of the team must be an active member who can work on projects, or already be on the team or have logged time in it.",
            NotEligibleMessage);
    }

    /// <summary>Un rol vale si existe en la empresa y además no está archivado, o se cotizó en este proyecto, o es el que esa persona ya tenía.
    /// Los roles de otra empresa no están en la lista del tenant: no se distinguen de uno inexistente.</summary>
    private static void EnsureRolesAreValid(
        ProjectRateCard card, IReadOnlyDictionary<Guid, Guid> held, IReadOnlyList<ProjectTeamMemberRequest> rows) =>
        ThrowIfAnyRowIsBad(
            rows,
            row => row.RoleId is { } roleId
                && !(card.Find(roleId) is { } role
                    && (!role.IsArchived || card.IsQuoted(roleId) || held.GetValueOrDefault(row.MemberId!.Value) == roleId)),
            "RoleId",
            ProjectsErrorCodes.TeamRoleInvalid,
            "Every role must exist in the tenant and not be archived, unless it was quoted in this project or the member already had it.",
            InvalidRoleMessage);

    /// <summary>Si alguna fila no cumple, un 422 con todas las filas malas en <c>Members[i].{field}</c>; si no, no hace nada.</summary>
    private static void ThrowIfAnyRowIsBad(
        IReadOnlyList<ProjectTeamMemberRequest> rows,
        Func<ProjectTeamMemberRequest, bool> isBad,
        string field,
        string code,
        string message,
        string[] fieldMessage)
    {
        var bad = rows.Select((row, index) => (row, index)).Where(item => isBad(item.row)).ToList();
        if (bad.Count == 0)
        {
            return;
        }

        throw new ProjectsDomainException(
            code,
            message,
            bad.ToDictionary(item => $"Members[{item.index}].{field}", _ => fieldMessage, StringComparer.Ordinal));
    }
}
