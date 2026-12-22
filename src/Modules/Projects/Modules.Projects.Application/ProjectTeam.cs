using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record GetProjectTeamQuery(Guid TenantId, Guid ProjectId) : IQuery<ProjectTeamDto>;

/// <summary>
/// La forma del cuerpo de <c>PUT …/team</c> (spec 2026-12-22, tarjeta 645). Valida el cuerpo y no el comando para que la ruta del error sea
/// <c>Members[i].Campo</c>. Sólo mira lo que cualquiera puede comprobar sin la base: <c>members</c> presente (vacío vale), cada fila con persona,
/// la persona sin repetir (el 422 marca la fila repetida, no la primera) y un <c>roleId</c> que, si viene, no sea vacío. <c>roleId</c>
/// <c>null</c> es «sin rol». Quién puede estar en el equipo y qué roles valen lo decide el handler: depende de la empresa y del proyecto.
/// </summary>
public sealed class ReplaceProjectTeamValidator : AbstractValidator<ReplaceProjectTeamRequest>
{
    public ReplaceProjectTeamValidator()
    {
        RuleFor(request => request.Members).NotNull();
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
            .Custom((row, context) =>
            {
                // La primera fila de cada persona vale; las siguientes se marcan. Se compara por referencia: dos filas iguales siguen siendo dos.
                if (row?.MemberId is not { } memberId || memberId == Guid.Empty)
                {
                    return;
                }

                var first = context.InstanceToValidate.Members!.First(item => item?.MemberId == memberId);
                if (!ReferenceEquals(first, row))
                {
                    context.AddFailure("MemberId", "Esta persona ya está en la lista.");
                }
            });
    }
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
    IProjectsMemberDirectory members)
{
    public async Task<ProjectTeamDto> ComposeAsync(
        Guid tenantId, Project project, ProjectBillingSettings? settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);

        var plan = await planReader.ReadAsync(tenantId, project, cancellationToken);
        var card = new ProjectRateCard(
            await roles.ListAsync(tenantId, cancellationToken),
            plan.RoleRates.ToDictionary(rate => rate.RoleId, rate => rate.HourlyRate));

        var assigned = (settings?.Team ?? []).ToDictionary(member => member.MemberId, member => member.RoleId);
        var memberIds = assigned.Keys
            .Union(await timeEntries.ListMemberIdsByProjectAsync(tenantId, project.Id, cancellationToken))
            .ToList();
        var names = await members.FindNamesAsync(tenantId, memberIds, cancellationToken);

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
