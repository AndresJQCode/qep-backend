using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Messaging.Domain;
using Modules.Tenancy.Application;

namespace Modules.Messaging.Application;

// Spec 2026-12-06 §2: los equipos de la bandeja. Leer pide messaging.conversation.read; crear, editar y borrar, messaging.team.manage.

/// <summary>Una persona del equipo (o elegible para él), en lo mínimo que el formulario dibuja. Sin <c>IsMe</c>: el formulario no transfiere nada.</summary>
public sealed record TeamMemberDto(Guid MemberId, string DisplayName);

/// <summary><c>Members</c> sólo trae a quien hoy puede atender conversaciones: quien perdió el acceso no se muestra y su fila se limpia al
/// siguiente guardado del equipo (D5). Siempre presente, vacía si el equipo no tiene a nadie.</summary>
public sealed record TeamDto(Guid Id, string Name, IReadOnlyList<TeamMemberDto> Members, DateTimeOffset UpdatedAt, long Version);

/// <summary><c>People</c> son las personas elegibles (las mismas de <c>GET /messaging/assignees</c>): el formulario dibuja las casillas sin otra
/// llamada, como <c>BusinessHoursListDto.Connections</c> con las conexiones.</summary>
public sealed record TeamListDto(IReadOnlyList<TeamDto> Items, IReadOnlyList<TeamMemberDto> People);

/// <summary>Opcional campo a campo para que un cuerpo incompleto salga 422 con el mapa <c>errors</c>, no 400 del binder.</summary>
public sealed record SaveTeamRequest(string? Name, IReadOnlyList<Guid>? MemberIds);

/// <summary>Los textos de <c>errors</c>, tuteando.</summary>
public static class TeamMessages
{
    public const string Name = "Escribe un nombre de hasta 60 caracteres.";

    public const string MemberIdsRequired = "Envía la lista de personas, aunque esté vacía.";

    public const string MemberIds = "Cada persona se elige una sola vez.";

    public const string UnknownMember = "Una de las personas no puede atender conversaciones en este negocio.";
}

/// <summary>Texto libre y listas: el validador da el campo que el dominio (<c>name_invalid</c>) no puede dar. Los nombres de propiedad van
/// tal cual (<c>Name</c>, <c>MemberIds</c>) para que el mapa <c>errors</c> case con el formulario.</summary>
public sealed class SaveTeamRequestValidator : AbstractValidator<SaveTeamRequest>
{
    public SaveTeamRequestValidator()
    {
        RuleFor(request => request.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= Team.NameMaxLength)
            .WithMessage(TeamMessages.Name);

        RuleFor(request => request.MemberIds).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage(TeamMessages.MemberIdsRequired)
            .Must(ids => ids!.Distinct().Count() == ids!.Count).WithMessage(TeamMessages.MemberIds);
    }
}

public sealed record ListTeamsQuery(Guid TenantId) : IQuery<TeamListDto>;

public sealed record CreateTeamCommand(Guid TenantId, SaveTeamRequest Request) : ICommand<TeamDto>;

public sealed record UpdateTeamCommand(Guid TenantId, Guid TeamId, long ExpectedVersion, SaveTeamRequest Request) : ICommand<TeamDto>;

public sealed record DeleteTeamCommand(Guid TenantId, Guid TeamId, long ExpectedVersion) : ICommand<bool>;

internal static class TeamSupport
{
    public static ResourceNotFoundException NotFound(Guid teamId) =>
        new(MessagingErrorCodes.TeamNotFound, $"Team '{teamId}' was not found.");

    /// <summary>Equivalente de <c>BusinessHoursSupport.EnsureVersion</c>: la versión del If-Match tiene que ser la vigente.</summary>
    public static void EnsureVersion(Team team, long expectedVersion)
    {
        if (team.Version != expectedVersion)
        {
            throw new RequestConcurrencyException("concurrency.conflict", "The team changed since it was loaded.");
        }
    }

    public static TeamDto ToDto(Team team, IReadOnlyList<TeamMemberDto> members) =>
        new(team.Id, team.Name, members, team.UpdatedAt, team.Version);

    /// <summary>D5: <c>MemberIds</c> reemplaza por completo la pertenencia del equipo. Quien no está entre los que hoy pueden atender
    /// (<see cref="IMessagingAssignees.ListAsync"/>) es 422 en <c>MemberIds</c>. Las filas del equipo cuya persona ya no es elegible se limpian
    /// en la misma transacción y no cuentan como cambio. Devuelve las personas vigentes por nombre y si cambió la pertenencia viva (lo que se
    /// audita).</summary>
    public static async Task<(IReadOnlyList<TeamMemberDto> Members, bool Changed)> ApplyMembersAsync(
        ITeamRepository repository,
        IMessagingAssignees assignees,
        Guid tenantId,
        Team team,
        IReadOnlyList<Guid> memberIds,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var eligible = await assignees.ListAsync(tenantId, cancellationToken);
        var eligibleIds = eligible.Select(person => person.MemberId).ToHashSet();
        if (memberIds.Any(id => !eligibleIds.Contains(id)))
        {
            throw new ValidationException([new ValidationFailure(nameof(SaveTeamRequest.MemberIds), TeamMessages.UnknownMember)]);
        }

        var wanted = memberIds.ToHashSet();
        var rows = await repository.ListMembersAsync(tenantId, team.Id, cancellationToken);
        var changed = false;
        foreach (var row in rows)
        {
            if (!eligibleIds.Contains(row.MemberId))
            {
                repository.RemoveMember(row);
            }
            else if (!wanted.Contains(row.MemberId))
            {
                repository.RemoveMember(row);
                changed = true;
            }
        }

        var existing = rows.Select(row => row.MemberId).ToHashSet();
        foreach (var memberId in memberIds.Where(id => !existing.Contains(id)))
        {
            repository.AddMember(TeamMember.Create(team.Id, memberId, tenantId, now));
            changed = true;
        }

        return (ToPeople(eligible.Where(person => wanted.Contains(person.MemberId))), changed);
    }

    /// <summary>Por nombre con el mismo comparador de <c>MessagingAssignees.ListAsync</c>.</summary>
    public static IReadOnlyList<TeamMemberDto> ToPeople(IEnumerable<AssigneeDto> people) =>
        people.OrderBy(person => person.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(person => new TeamMemberDto(person.MemberId, person.DisplayName))
            .ToArray();
}

/// <summary><c>GET /teams</c>: completa, sin paginar. Cada equipo trae sólo a las personas que hoy pueden atender; <c>People</c> trae a todas
/// las elegibles para el formulario.</summary>
public sealed class ListTeamsHandler(
    ITeamRepository repository,
    IMessagingAssignees assignees,
    ITenantModules tenantModules,
    IExecutionContext executionContext)
    : IQueryHandler<ListTeamsQuery, TeamListDto>
{
    public async Task<TeamListDto> HandleAsync(ListTeamsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, query.TenantId, MessagingPermissions.ConversationRead, cancellationToken);
        var eligible = await assignees.ListAsync(query.TenantId, cancellationToken);
        var teams = await repository.ListAsync(query.TenantId, cancellationToken);
        var memberships = await repository.ListMembershipsAsync(query.TenantId, cancellationToken);
        var membersByTeam = memberships.ToLookup(row => row.TeamId, row => row.MemberId);

        return new TeamListDto(
            teams.Select(team =>
            {
                var ids = membersByTeam[team.Id].ToHashSet();
                return TeamSupport.ToDto(team, TeamSupport.ToPeople(eligible.Where(person => ids.Contains(person.MemberId))));
            }).ToArray(),
            TeamSupport.ToPeople(eligible));
    }
}

public sealed class CreateTeamHandler(
    ITeamRepository repository,
    IMessagingAssignees assignees,
    IMessagingUnitOfWork unitOfWork,
    IMessagingAuditRecorder audit,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IValidator<SaveTeamRequest> validator)
    : ICommandHandler<CreateTeamCommand, TeamDto>
{
    public async Task<TeamDto> HandleAsync(CreateTeamCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, command.TenantId, MessagingPermissions.TeamManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var request = command.Request;

        var team = Team.Create(command.TenantId, request.Name, now);
        repository.Add(team);
        var (members, changed) = await TeamSupport.ApplyMembersAsync(
            repository, assignees, command.TenantId, team, request.MemberIds!, now, cancellationToken);

        audit.RecordTeam(command.TenantId, executionContext.SubjectId, MessagingAuditActions.TeamCreated, team.Id, now);
        if (changed)
        {
            audit.RecordTeam(command.TenantId, executionContext.SubjectId, MessagingAuditActions.TeamMembersChanged, team.Id, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return TeamSupport.ToDto(team, members);
    }
}

/// <summary><c>PUT /teams/{id}</c> con <c>If-Match</c>: reemplaza el nombre y las personas. Ajeno o inexistente es 404; versión vieja, 412.</summary>
public sealed class UpdateTeamHandler(
    ITeamRepository repository,
    IMessagingAssignees assignees,
    IMessagingUnitOfWork unitOfWork,
    IMessagingAuditRecorder audit,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IValidator<SaveTeamRequest> validator)
    : ICommandHandler<UpdateTeamCommand, TeamDto>
{
    public async Task<TeamDto> HandleAsync(UpdateTeamCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, command.TenantId, MessagingPermissions.TeamManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var team = await repository.FindAsync(command.TenantId, command.TeamId, cancellationToken)
            ?? throw TeamSupport.NotFound(command.TeamId);
        TeamSupport.EnsureVersion(team, command.ExpectedVersion);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        var request = command.Request;

        team.Update(request.Name, now);
        var (members, changed) = await TeamSupport.ApplyMembersAsync(
            repository, assignees, command.TenantId, team, request.MemberIds!, now, cancellationToken);

        audit.RecordTeam(command.TenantId, executionContext.SubjectId, MessagingAuditActions.TeamUpdated, team.Id, now);
        if (changed)
        {
            audit.RecordTeam(command.TenantId, executionContext.SubjectId, MessagingAuditActions.TeamMembersChanged, team.Id, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return TeamSupport.ToDto(team, members);
    }
}

/// <summary><c>DELETE /teams/{id}</c> con <c>If-Match</c>: se permite con personas (D4) y la pertenencia cae en cascada en la misma transacción.</summary>
public sealed class DeleteTeamHandler(
    ITeamRepository repository,
    IMessagingUnitOfWork unitOfWork,
    IMessagingAuditRecorder audit,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IExecutionContext executionContext)
    : ICommandHandler<DeleteTeamCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteTeamCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await MessagingAuthorization.EnsureAsync(executionContext, tenantModules, command.TenantId, MessagingPermissions.TeamManage, cancellationToken);
        var team = await repository.FindAsync(command.TenantId, command.TeamId, cancellationToken)
            ?? throw TeamSupport.NotFound(command.TeamId);
        TeamSupport.EnsureVersion(team, command.ExpectedVersion);

        repository.Remove(team);
        var now = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).UtcNow;
        audit.RecordTeam(command.TenantId, executionContext.SubjectId, MessagingAuditActions.TeamDeleted, team.Id, now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return true;
    }
}
