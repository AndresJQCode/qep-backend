using BuildingBlocks.Application;
using FluentValidation;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Application;

public sealed record ListServiceTypesQuery(Guid TenantId) : IQuery<IReadOnlyList<ServiceTypeDto>>;

public sealed record CreateServiceTypeCommand(Guid TenantId, ServiceTypeWriteRequest Request) : ICommand<ServiceTypeDto>;

public sealed record UpdateServiceTypeCommand(Guid TenantId, Guid Id, ServiceTypeWriteRequest Request) : ICommand<ServiceTypeDto>;

public sealed record ArchiveServiceTypeCommand(Guid TenantId, Guid Id) : ICommand<ServiceTypeDto>;

public sealed record RestoreServiceTypeCommand(Guid TenantId, Guid Id) : ICommand<ServiceTypeDto>;

/// <summary>Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el validador da el campo, el dominio el código.</summary>
public sealed class ServiceTypeWriteValidator : AbstractValidator<ServiceTypeWriteRequest>
{
    public ServiceTypeWriteValidator()
    {
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Escribe el nombre del tipo de servicio.")
            .Must(name => name!.Trim().Length <= ServiceType.NameMaxLength)
            .WithMessage($"El nombre del tipo de servicio admite hasta {ServiceType.NameMaxLength} caracteres.");
        RuleFor(request => request.VariantId)
            .Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Elige la variante del servicio.")
            .NotEqual(Guid.Empty).WithMessage("Elige la variante del servicio.");
        RuleFor(request => request.IsDefault).NotNull();
    }
}

/// <summary>
/// La variante de servicio que respalda a un tipo: activa (variante y producto) y de un producto de tipo servicio. Un solo código para
/// «no existe», «es de otro tenant», «está inactiva» y «no es un servicio» (calco de <c>ProjectScopeApplication.ResolveServiceAsync</c>).
/// </summary>
public sealed class ServiceVariantResolver(IProjectsCatalogLookup catalog)
{
    public async Task<ProjectsVariantFacts> ResolveAsync(Guid tenantId, Guid variantId, CancellationToken cancellationToken)
    {
        var found = await catalog.FindVariantsAsync(tenantId, [variantId], cancellationToken);
        if (!found.TryGetValue(variantId, out var variant) || !variant.IsActive || !variant.IsService)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ServiceTypeVariantInvalid,
                "The variant must be an active service of the tenant catalog.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["VariantId"] = ["Elige una variante de servicio activa de tu catálogo."],
                });
        }

        return variant;
    }

    public static ServiceVariantSnapshot SnapshotOf(ProjectsVariantFacts facts) =>
        new(facts.VariantId, facts.ProductId, facts.Name, facts.Code);
}

/// <summary>
/// Arma los <see cref="ServiceTypeDto"/> de una lista en un lote: una llamada al catálogo y, sólo con el módulo <c>siigo</c> o el <c>invoicing</c>
/// prendido (o el tenant del stub, sin fila), una a los códigos de Siigo.
/// </summary>
public sealed class ServiceTypeComposer(
    IProjectsCatalogLookup catalog,
    IProjectsSiigoCodes siigoCodes,
    ITenantModules tenantModules)
{
    public async Task<IReadOnlyList<ServiceTypeDto>> ComposeAsync(
        Guid tenantId, IReadOnlyCollection<ServiceType> types, CancellationToken cancellationToken)
    {
        if (types.Count == 0)
        {
            return [];
        }

        var variantIds = types.Select(type => type.Variant.VariantId).Distinct().ToArray();
        var facts = await catalog.FindVariantsAsync(tenantId, variantIds, cancellationToken);
        var modules = await tenantModules.FindAsync(tenantId, cancellationToken);
        // Siigo o Facturación electrónica: las rutas de Siigo aceptan cualquiera de los dos (la regla de SiigoAuthorization, que es interna
        // de Siigo y no se comparte) hasta que la rebanada 7 retire la equivalencia.
        var codes = modules is null || modules.IsEnabled(TenantModuleKeys.Siigo) || modules.IsEnabled(TenantModuleKeys.Invoicing)
            ? await siigoCodes.FindAsync(tenantId, variantIds, cancellationToken)
            : new Dictionary<Guid, string>();

        return types
            .OrderBy(type => type.Name, StringComparer.InvariantCultureIgnoreCase)
            .ThenBy(type => type.Id)
            .Select(type =>
            {
                var snapshot = type.Variant;
                var found = facts.GetValueOrDefault(snapshot.VariantId);
                return new ServiceTypeDto(
                    type.Id,
                    type.Name,
                    found?.ProductId ?? snapshot.ProductId,
                    snapshot.VariantId,
                    found?.Name ?? snapshot.Name,
                    found?.Code ?? snapshot.Code,
                    found?.TaxPercentage,
                    found?.TaxKind,
                    codes.GetValueOrDefault(snapshot.VariantId),
                    type.IsDefault,
                    found is { IsActive: true, IsService: true },
                    type.IsArchived);
            })
            .ToList();
    }

    public async Task<ServiceTypeDto> ComposeOneAsync(Guid tenantId, ServiceType type, CancellationToken cancellationToken) =>
        (await ComposeAsync(tenantId, [type], cancellationToken))[0];
}

public sealed class ListServiceTypesHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IServiceTypeRepository types,
    ServiceTypeComposer composer)
    : IQueryHandler<ListServiceTypesQuery, IReadOnlyList<ServiceTypeDto>>
{
    public async Task<IReadOnlyList<ServiceTypeDto>> HandleAsync(ListServiceTypesQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.Read, cancellationToken);

        return await composer.ComposeAsync(
            query.TenantId, await types.ListAsync(query.TenantId, cancellationToken), cancellationToken);
    }
}

/// <summary>Crea el tipo; con <c>isDefault</c>, en una transacción, desmarca el actual y marca el nuevo.</summary>
public sealed class CreateServiceTypeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IServiceTypeRepository types,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ServiceTypeWriteRequest> validator,
    ServiceVariantResolver variantResolver,
    ServiceTypeComposer composer)
    : ICommandHandler<CreateServiceTypeCommand, ServiceTypeDto>
{
    public async Task<ServiceTypeDto> HandleAsync(CreateServiceTypeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var variant = await variantResolver.ResolveAsync(command.TenantId, command.Request.VariantId!.Value, cancellationToken);
        var now = clock.UtcNow;
        var type = ServiceType.Create(command.TenantId, command.Request.Name!, ServiceVariantResolver.SnapshotOf(variant), now);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (command.Request.IsDefault == true)
        {
            await ServiceTypeDefaults.MoveDefaultToAsync(
                type, types, unitOfWork, auditPublisher, executionContext.SubjectId, now, cancellationToken);
        }

        types.Add(type);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ServiceTypeCreated,
            ProjectsAuditActions.Resources.ServiceType,
            type.Id.ToString(),
            "success",
            ["name", "variantId", "isDefault"],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await composer.ComposeOneAsync(command.TenantId, type, cancellationToken);
    }
}

/// <summary>La variante se revalida sólo si cambió: un tipo cuya variante dejó de estar disponible se puede renombrar.</summary>
public sealed class UpdateServiceTypeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IServiceTypeRepository types,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IValidator<ServiceTypeWriteRequest> validator,
    ServiceVariantResolver variantResolver,
    ServiceTypeComposer composer)
    : ICommandHandler<UpdateServiceTypeCommand, ServiceTypeDto>
{
    public async Task<ServiceTypeDto> HandleAsync(UpdateServiceTypeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);

        var type = await types.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw ProjectsNotFound.ServiceType(command.Id);
        var variantId = command.Request.VariantId!.Value;
        var snapshot = variantId == type.Variant.VariantId
            ? type.Variant
            : ServiceVariantResolver.SnapshotOf(await variantResolver.ResolveAsync(command.TenantId, variantId, cancellationToken));
        var now = clock.UtcNow;

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        type.Update(command.Request.Name!, snapshot, now);
        if (command.Request.IsDefault == true)
        {
            await ServiceTypeDefaults.MoveDefaultToAsync(
                type, types, unitOfWork, auditPublisher, executionContext.SubjectId, now, cancellationToken);
        }
        else
        {
            type.UnmarkDefault(now);
        }

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            ProjectsAuditActions.ServiceTypeUpdated,
            ProjectsAuditActions.Resources.ServiceType,
            type.Id.ToString(),
            "success",
            ["name", "variantId", "isDefault"],
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await composer.ComposeOneAsync(command.TenantId, type, cancellationToken);
    }
}

/// <summary>Idempotente: archivar uno archivado responde 200 sin auditar ni subir la versión.</summary>
public sealed class ArchiveServiceTypeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IServiceTypeRepository types,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ServiceTypeComposer composer)
    : ICommandHandler<ArchiveServiceTypeCommand, ServiceTypeDto>
{
    public async Task<ServiceTypeDto> HandleAsync(ArchiveServiceTypeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        var type = await types.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw ProjectsNotFound.ServiceType(command.Id);

        var now = clock.UtcNow;
        if (type.Archive(now))
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.ServiceTypeArchived,
                ProjectsAuditActions.Resources.ServiceType,
                type.Id.ToString(),
                "success",
                ["archived", "isDefault"],
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeOneAsync(command.TenantId, type, cancellationToken);
    }
}

public sealed class RestoreServiceTypeHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IClock clock,
    IServiceTypeRepository types,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    ServiceTypeComposer composer)
    : ICommandHandler<RestoreServiceTypeCommand, ServiceTypeDto>
{
    public async Task<ServiceTypeDto> HandleAsync(RestoreServiceTypeCommand command, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, command.TenantId, ProjectsPermissions.Manage, cancellationToken);
        var type = await types.FindAsync(command.TenantId, command.Id, cancellationToken)
            ?? throw ProjectsNotFound.ServiceType(command.Id);

        var now = clock.UtcNow;
        if (type.Restore(now))
        {
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                ProjectsAuditActions.ServiceTypeRestored,
                ProjectsAuditActions.Resources.ServiceType,
                type.Id.ToString(),
                "success",
                ["archived"],
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeOneAsync(command.TenantId, type, cancellationToken);
    }
}

/// <summary>
/// A lo sumo un tipo por defecto por tenant (índice único parcial). Para moverlo hay que desmarcar el actual y guardar <b>antes</b> de
/// marcar el nuevo: dos <c>UPDATE</c> en un solo guardado podrían ir en el orden contrario y chocar con el índice. Por eso corre dentro
/// de la transacción del handler.
/// </summary>
internal static class ServiceTypeDefaults
{
    public static async Task MoveDefaultToAsync(
        ServiceType next,
        IServiceTypeRepository types,
        IProjectsUnitOfWork unitOfWork,
        IProjectsAuditPublisher auditPublisher,
        Guid actorId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Antes de tocar nada: un tipo archivado no puede ser el de por defecto (validation.failed en isDefault).
        var current = await types.FindDefaultAsync(next.TenantId, cancellationToken);
        if (current is not null && current.Id != next.Id)
        {
            if (next.IsArchived)
            {
                next.MarkDefault(now);
            }

            current.UnmarkDefault(now);
            auditPublisher.Publish(
                next.TenantId,
                actorId,
                ProjectsAuditActions.ServiceTypeUpdated,
                ProjectsAuditActions.Resources.ServiceType,
                current.Id.ToString(),
                "success",
                ["isDefault"],
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        next.MarkDefault(now);
    }
}
