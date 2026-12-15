using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ListProjectRolesQuery(Guid TenantId) : IQuery<IReadOnlyList<ProjectRoleDto>>;

public sealed record ReplaceProjectRolesCommand(Guid TenantId, ReplaceProjectRolesRequest Request)
    : ICommand<IReadOnlyList<ProjectRoleDto>>;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el validador da el campo (<c>Roles[1].Name</c>), el dominio el código
/// (<c>projects.role.name_taken</c>). Valida el cuerpo y no el comando para que la ruta del error sea <c>Roles[i].Campo</c>.
/// </summary>
public sealed class ReplaceProjectRolesValidator : AbstractValidator<ReplaceProjectRolesRequest>
{
    public ReplaceProjectRolesValidator()
    {
        RuleFor(request => request.Roles).NotNull();
        RuleForEach(request => request.Roles)
            .NotNull()
            .ChildRules(role =>
            {
                role.RuleFor(item => item!.Id)
                    .NotNull()
                    .NotEqual(Guid.Empty);
                role.RuleFor(item => item!.Name)
                    .Cascade(CascadeMode.Stop)
                    .NotEmpty().WithMessage("Escribe el nombre del rol.")
                    .Must(name => name!.Trim().Length <= ProjectRole.NameMaxLength)
                    .WithMessage($"El nombre del rol admite hasta {ProjectRole.NameMaxLength} caracteres.");
                role.RuleFor(item => item!.HourlyRate)
                    .Cascade(CascadeMode.Stop)
                    .NotNull().WithMessage("Escribe la tarifa por hora.")
                    .GreaterThanOrEqualTo(0m).WithMessage("La tarifa no puede ser negativa.")
                    .LessThanOrEqualTo(ProjectRole.MaxHourlyRate).WithMessage("La tarifa es demasiado alta.")
                    .Must(rate => decimal.Round(rate!.Value, 2) == rate).WithMessage("La tarifa admite hasta dos decimales.");
                role.RuleFor(item => item!.Archived).NotNull();
            });
    }
}

/// <summary>La lista de roles del tenant, en el orden guardado y con los archivados. Sin <c>projects.manage</c> la tarifa sale <c>null</c>.</summary>
public sealed class ListProjectRolesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRoleRepository roles,
    IProjectRoleQuotationCounts quotationCounts)
    : IQueryHandler<ListProjectRolesQuery, IReadOnlyList<ProjectRoleDto>>
{
    public async Task<IReadOnlyList<ProjectRoleDto>> HandleAsync(ListProjectRolesQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        return ProjectRoleMapping.ToDtos(
            await roles.ListAsync(query.TenantId, cancellationToken),
            await quotationCounts.CountAsync(query.TenantId, cancellationToken),
            ProjectsAuthorization.CanSeeRates(executionContext));
    }
}

/// <summary>
/// Guarda la lista entera de roles en ese orden: crea los nuevos, renombra, cambia tarifa, archiva y restaura. Un rol guardado que
/// falta en el cuerpo es <c>validation.failed</c> en <c>Roles</c>: se archiva, no se borra.
/// </summary>
public sealed class ReplaceProjectRolesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRoleRepository roles,
    IProjectRoleQuotationCounts quotationCounts,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ReplaceProjectRolesRequest> validator)
    : ICommandHandler<ReplaceProjectRolesCommand, IReadOnlyList<ProjectRoleDto>>
{
    private static readonly string[] ChangedFields = ["roles"];

    public async Task<IReadOnlyList<ProjectRoleDto>> HandleAsync(
        ReplaceProjectRolesCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        // El validador ya garantizó que ningún campo es nulo.
        var inputs = command.Request.Roles!
            .Select(role => new ProjectRoleInput(role!.Id!.Value, role.Name!, role.HourlyRate!.Value, role.Archived!.Value))
            .ToList();
        var now = clock.UtcNow;
        var current = await roles.ListAsync(command.TenantId, cancellationToken);
        foreach (var created in ProjectRoleCatalog.Replace(command.TenantId, current, inputs, now))
        {
            roles.Add(created);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.RolesReplaced,
            ProjectsAuditActions.Resources.RoleList,
            command.TenantId.ToString(),
            "success",
            ChangedFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ProjectRoleMapping.ToDtos(
            await roles.ListAsync(command.TenantId, cancellationToken),
            await quotationCounts.CountAsync(command.TenantId, cancellationToken),
            ProjectsAuthorization.CanSeeRates(executionContext));
    }
}

internal static class ProjectRoleMapping
{
    // QuotationCount sale del puerto de Quotations (D-17); el rol que ninguna cotización usa no aparece en él y vale 0.
    public static IReadOnlyList<ProjectRoleDto> ToDtos(
        IReadOnlyList<ProjectRole> roles, IReadOnlyDictionary<Guid, int> quotationCounts, bool canSeeRates) =>
        roles
            .OrderBy(role => role.Position)
            .Select(role => new ProjectRoleDto(
                role.Id,
                role.Name,
                canSeeRates ? role.HourlyRate : null,
                role.IsArchived,
                quotationCounts.GetValueOrDefault(role.Id)))
            .ToList();
}
