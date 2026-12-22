using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Suppliers.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Suppliers en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class SuppliersRegistration
{
    /// <summary>Casos de uso y validadores de Suppliers, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddSuppliersModule(this IServiceCollection services)
    {
        // Suppliers, spec 2026-10-23. Los ocho a mano, como los demás: un handler olvidado compila y
        // responde 500 en runtime.
        services.AddScoped<
            IQueryHandler<ListSuppliersQuery, SupplierPage>,
            ListSuppliersHandler>();
        services.AddScoped<
            IQueryHandler<ListSupplierCategoriesQuery, IReadOnlyList<string>>,
            ListSupplierCategoriesHandler>();
        services.AddScoped<
            IQueryHandler<GetSupplierQuery, SupplierResponse>,
            GetSupplierHandler>();
        services.AddScoped<
            ICommandHandler<CreateSupplierCommand, SupplierResponse>,
            CreateSupplierHandler>();
        services.AddScoped<
            ICommandHandler<UpdateSupplierCommand, SupplierResponse>,
            UpdateSupplierHandler>();
        services.AddScoped<
            ICommandHandler<ActivateSupplierCommand, SupplierResponse>,
            ActivateSupplierHandler>();
        services.AddScoped<
            ICommandHandler<DeactivateSupplierCommand, SupplierResponse>,
            DeactivateSupplierHandler>();
        services.AddScoped<ICommandHandler<DeleteSupplierCommand, bool>, DeleteSupplierHandler>();
        services.AddScoped<
            ICommandHandler<ExportSuppliersCommand, ExportSuppliersResult>,
            ExportSuppliersHandler>();
        services.AddValidatorsFromAssemblyContaining<CreateSupplierValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Suppliers: conectan el módulo con otros módulos o con el host, que Suppliers no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddSuppliersModuleAdapters(this IServiceCollection services)
    {
        // Y entre `suppliers` y `storage`, con el mismo adaptador para su exportación.
        services.AddScoped<ISupplierExportStorage, SupplierExportStorage>();

        // Mismo patrón para `suppliers`: el puerto es suyo y el composition root lo cablea contra
        // los repositorios de Geography.
        services.AddScoped<ISupplierGeographyLookup, SupplierGeographyLookup>();
        // Y la adenda del contrato: el estado de la relación con el mayorista en la lista y el detalle de proveedores.
        services.AddScoped<ISupplierRelationshipLookup, SuppliersWholesaleRelationshipLookup>();
        // Spec 2026-12-08: si el proveedor tiene órdenes de compra, para eliminarlo y para el canDelete de su detalle.
        services.AddScoped<ISupplierPurchaseOrders, SupplierPurchaseOrders>();
        // Tarjeta 611: los vínculos del proveedor con productos propios se borran con él.
        services.AddScoped<ISupplierDeletionCleanup, SupplierDeletionCleanup>();
        return services;
    }

    /// <summary>Los permisos de Suppliers, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddSuppliersModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-10-23 D-14: proveedores exige el módulo suppliers.
        services.AddSingleton(new PermissionDefinition(
            SuppliersPermissions.Read,
            "Ver proveedores",
            "Permite ver el directorio de proveedores y exportarlo.",
            "Suppliers",
            "low",
            RequiredModules: [ModuleKeys.Suppliers])
        {
            Shape = new("suppliers.supplier", "Proveedores", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            SuppliersPermissions.Manage,
            "Gestionar proveedores",
            "Permite crear, editar, activar y desactivar proveedores.",
            "Suppliers",
            "medium",
            RequiredModules: [ModuleKeys.Suppliers])
        {
            Shape = new("suppliers.supplier", "Proveedores", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Suppliers: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddSuppliersModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddSuppliersModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-10-23 D-14: la otra mitad de los permisos de proveedores; sin ella el síntoma es 500.
            .AddPolicy(
                SuppliersPermissions.Read,
                policy => AddPermissionRequirement(policy, SuppliersPermissions.Read))
            .AddPolicy(
                SuppliersPermissions.Manage,
                policy => AddPermissionRequirement(policy, SuppliersPermissions.Manage));
}
