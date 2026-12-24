using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

public sealed record ListProjectRoleCostsQuery(Guid TenantId) : IQuery<IReadOnlyList<ProjectRoleCostDto>>;

public sealed record SetProjectRoleCostCommand(Guid TenantId, Guid RoleId, SetProjectRoleCostRequest Request) : ICommand<ProjectRoleCostDto>;

/// <summary>El cuerpo de <c>PUT …/roles/{roleId}/cost</c>. <c>hourlyCost</c> ausente es un error, no «quitar el costo»: no hay ruta para borrar una
/// fila. Sin <c>currency</c> es la moneda de la empresa al guardar, y con ella se escribe el de otra del catálogo (para un proyecto cotizado en
/// otra moneda).</summary>
public sealed record SetProjectRoleCostRequest(decimal? HourlyCost, DateOnly? EffectiveFrom, string? Currency);

/// <summary>Un costo guardado. Lleva la moneda porque no se convierte entre monedas: la pantalla dibuja una columna por cada una.</summary>
public sealed record RoleCostDto(string Currency, decimal HourlyCost, DateOnly EffectiveFrom);

/// <summary>
/// Los costos de un rol. Lleva <c>roleId</c> sin nombre: la misma pantalla ya pide <c>GET /projects/roles</c>, que no muestra costos.
/// <c>hourlyCost</c> y <c>effectiveFrom</c> son el vigente hoy en la moneda de la empresa (<c>null</c> = no tiene, distinto de 0);
/// <c>costs</c> es el vigente hoy en cada moneda, en el orden del catálogo; <c>history</c> es todo lo guardado, también lo futuro, de la fecha más
/// nueva a la más vieja. Las dos listas viajan vacías, nunca <c>null</c>.
/// </summary>
public sealed record ProjectRoleCostDto(
    Guid RoleId,
    decimal? HourlyCost,
    DateOnly? EffectiveFrom,
    IReadOnlyList<RoleCostDto> Costs,
    IReadOnlyList<RoleCostDto> History);

public sealed class SetProjectRoleCostValidator : AbstractValidator<SetProjectRoleCostRequest>
{
    public SetProjectRoleCostValidator()
    {
        RuleFor(request => request.HourlyCost)
            .Cascade(CascadeMode.Stop)
            .HourlyAmount(
                "Escribe el costo por hora.", "El costo no puede ser negativo.", "El costo es demasiado alto.",
                "El costo admite hasta dos decimales.", ProjectRoleCost.MaxHourlyCost);
        RuleFor(request => request.EffectiveFrom)
            .NotNull().WithMessage("Elige desde cuándo rige el costo.");
        RuleFor(request => request.Currency)
            .Must(code => Currencies.IsSupported(code!)).WithMessage("Elige una moneda disponible.")
            .When(request => request.Currency is not null);
    }
}

internal static class ProjectRoleCostMapping
{
    /// <summary>La fila de un rol, la misma en el <c>GET</c> y en el <c>PUT</c>. <paramref name="today"/> es el de la empresa.</summary>
    public static ProjectRoleCostDto ToDto(
        Guid roleId, IReadOnlyList<ProjectRoleCost> costs, ProjectRoleCosts inForce, string tenantCurrency, DateOnly today)
    {
        var history = costs
            .Where(cost => cost.RoleId == roleId)
            .OrderByDescending(cost => cost.EffectiveFrom)
            .ThenBy(cost => Currencies.OrderOf(cost.Currency))
            .ToList();
        var current = history
            .Select(cost => cost.Currency)
            .Distinct()
            .OrderBy(Currencies.OrderOf)
            .Select(currency => inForce.InForce(roleId, currency, today))
            .OfType<ProjectRoleCost>()
            .ToList();
        var mine = inForce.InForce(roleId, tenantCurrency, today);
        return new ProjectRoleCostDto(
            roleId, mine?.HourlyCost, mine?.EffectiveFrom, [.. current.Select(RowOf)], [.. history.Select(RowOf)]);
    }

    private static RoleCostDto RowOf(ProjectRoleCost cost) => new(cost.Currency, cost.HourlyCost, cost.EffectiveFrom);
}

/// <summary>El costo de todos los roles de la empresa, también los archivados y los que no tienen (spec 2026-12-23, tarjeta 672). Pide
/// <c>projects.billing.manage</c>: quien gestiona proyectos ve tarifas, pero no costos.</summary>
public sealed class ListProjectRoleCostsHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRoleRepository roles,
    IProjectRoleCostRepository roleCosts,
    ITenantDefaultCurrency tenantDefaultCurrency,
    ITenantClock tenantClock)
    : IQueryHandler<ListProjectRoleCostsQuery, IReadOnlyList<ProjectRoleCostDto>>
{
    public async Task<IReadOnlyList<ProjectRoleCostDto>> HandleAsync(
        ListProjectRoleCostsQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var all = await roles.ListAsync(query.TenantId, cancellationToken);
        var costs = await roleCosts.ListAsync(query.TenantId, cancellationToken);
        var currency = await tenantDefaultCurrency.GetAsync(query.TenantId, cancellationToken);
        var today = (await tenantClock.GetAsync(query.TenantId, cancellationToken)).Today;
        var inForce = new ProjectRoleCosts(costs);
        return all
            .OrderBy(role => role.Position)
            .Select(role => ProjectRoleCostMapping.ToDto(role.Id, costs, inForce, currency, today))
            .ToList();
    }
}

/// <summary>
/// Guarda el costo de un rol en una moneda desde una fecha (spec 2026-12-23, tarjeta 672). Orden: permiso (403), validador (422), rol de la
/// empresa (404; uno de otra da el mismo) y, al guardar, 412 si otra alta de la misma celda ganó. La misma fecha reemplaza y lo demás no se toca.
/// El mismo costo en la misma fecha no guarda ni audita. La auditoría lleva sólo nombres de campos, nunca la cifra. Sin <c>If-Match</c>: cada
/// guardado escribe una sola celda.
/// </summary>
public sealed class SetProjectRoleCostHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IProjectRoleRepository roles,
    IProjectRoleCostRepository roleCosts,
    ITenantDefaultCurrency tenantDefaultCurrency,
    ITenantClock tenantClock,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<SetProjectRoleCostRequest> validator)
    : ICommandHandler<SetProjectRoleCostCommand, ProjectRoleCostDto>
{
    private static readonly string[] AddedFields = ["currency", "effectiveFrom", "hourlyCost"];
    private static readonly string[] ReplacedFields = ["hourlyCost"];

    public async Task<ProjectRoleCostDto> HandleAsync(SetProjectRoleCostCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        if ((await roles.ListAsync(command.TenantId, cancellationToken)).All(role => role.Id != command.RoleId))
        {
            throw ProjectsNotFound.Role(command.RoleId);
        }

        var tenantCurrency = await tenantDefaultCurrency.GetAsync(command.TenantId, cancellationToken);
        // El validador ya garantizó que la cifra y la fecha no son nulas.
        var currency = command.Request.Currency?.Trim().ToUpperInvariant() ?? tenantCurrency;
        var effectiveFrom = command.Request.EffectiveFrom!.Value;
        var hourlyCost = command.Request.HourlyCost!.Value;
        var now = clock.UtcNow;

        var existing = await roleCosts.FindAsync(command.TenantId, command.RoleId, currency, effectiveFrom, cancellationToken);
        if (existing is null)
        {
            roleCosts.Add(ProjectRoleCost.Create(command.TenantId, command.RoleId, currency, effectiveFrom, hourlyCost, now));
        }

        if (existing is null || existing.Replace(hourlyCost, now))
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.RoleCostSet,
                ProjectsAuditActions.Resources.Role,
                command.RoleId.ToString(),
                "success",
                existing is null ? AddedFields : ReplacedFields,
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var costs = await roleCosts.ListAsync(command.TenantId, cancellationToken);
        var today = (await tenantClock.GetAsync(command.TenantId, cancellationToken)).Today;
        return ProjectRoleCostMapping.ToDto(command.RoleId, costs, new ProjectRoleCosts(costs), tenantCurrency, today);
    }
}
