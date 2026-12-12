using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Purchases.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Purchases en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PurchasesRegistration
{
    /// <summary>Casos de uso y validadores de Purchases, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddPurchasesModule(this IServiceCollection services)
    {
        // Purchases, spec 2026-11-17. A mano: un handler olvidado responde 500.
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListPurchaseOrdersQuery, Modules.Purchases.Application.PurchaseOrdersResponse>,
            Modules.Purchases.Application.ListPurchaseOrdersHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.GetPurchaseOrderQuery, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.GetPurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.CreatePurchaseOrderCommand, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.CreatePurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.PreviewPurchaseOrderCommand, Modules.Purchases.Application.PurchaseOrderPreviewDto>,
            Modules.Purchases.Application.PreviewPurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.UpdatePurchaseOrderCommand, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.UpdatePurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.DeletePurchaseOrderCommand, bool>,
            Modules.Purchases.Application.DeletePurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.TransitionPurchaseOrderCommand, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.TransitionPurchaseOrderHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.ConfirmPurchaseOrderCommand, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.ConfirmPurchaseOrderHandler>();
        // Spec 2026-12-03: los ajustes de Compras por tenant. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.GetPurchasesSettingsQuery, Modules.Purchases.Application.PurchasesSettingsDto>,
            Modules.Purchases.Application.GetPurchasesSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.UpdatePurchasesSettingsCommand, Modules.Purchases.Application.PurchasesSettingsDto>,
            Modules.Purchases.Application.UpdatePurchasesSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.ResendPurchaseOrderEmailCommand, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.ResendPurchaseOrderEmailHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.GetPurchaseOrderPdfQuery, Modules.Purchases.Application.PurchaseOrderPdfFile>,
            Modules.Purchases.Application.GetPurchaseOrderPdfHandler>();
        services.AddScoped<Modules.Purchases.Application.PurchaseOrderComposer>();
        // El documento de la orden lo comparten la descarga del PDF y el correo al proveedor.
        services.AddScoped<
            Modules.Purchases.Application.IPurchaseOrderDocumentBuilder,
            Modules.Purchases.Application.PurchaseOrderDocumentBuilder>();
        services.AddScoped<Modules.Purchases.Application.PurchaseOrderEmailDelivery>();
        // El armado de líneas que comparten el alta, la edición y la vista previa (D-19).
        services.AddScoped<Modules.Purchases.Application.PurchaseOrderLineBuilder>();
        // Mayorista fase 3: el catálogo del mayorista de un proveedor vinculado y el aplicador de sus eventos (lo llama el
        // procesador del inbox de Compras en su scope por mensaje; los adaptadores de los puertos mayoristas van más abajo).
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListSupplierCatalogQuery, Modules.Purchases.Application.SupplierCatalogPageDto>,
            Modules.Purchases.Application.ListSupplierCatalogHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListSupplierCatalogCategoriesQuery, Modules.Purchases.Application.SupplierCatalogCategoriesDto>,
            Modules.Purchases.Application.ListSupplierCatalogCategoriesHandler>();
        services.AddScoped<Modules.Purchases.Application.WholesaleOrderEventApplier>();
        services.AddScoped<Modules.Purchases.Application.WmsInboundClosedApplier>();
        services.AddValidatorsFromAssemblyContaining<Modules.Purchases.Application.CreatePurchaseOrderValidator>();
        return services;
    }

    /// <summary>Los permisos de Purchases, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPurchasesModulePermissions(this IServiceCollection services)
    {
        // Spec 2026-11-17 (compras): con [purchases], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece; la API responde un 403 pelado, sin tenancy.module_not_enabled.
        services.AddSingleton(new PermissionDefinition(
            PurchasesPermissions.OrderRead,
            "Ver órdenes de compra",
            "Permite ver las órdenes de compra y descargar su PDF.",
            "Compras",
            "low",
            RequiredModules: [ModuleKeys.Purchases])
        {
            Shape = new("purchases.order", "Órdenes de compra", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PurchasesPermissions.OrderManage,
            "Gestionar órdenes de compra",
            "Permite crear, editar, enviar, confirmar, recibir y cancelar órdenes de compra.",
            "Compras",
            "medium",
            RequiredModules: [ModuleKeys.Purchases])
        {
            Shape = new("purchases.order", "Órdenes de compra", "manage"),
        });
        // Spec 2026-12-03 (compras, confirmar al enviar): mismo criterio de módulo que los otros dos; sólo admin.
        services.AddSingleton(new PermissionDefinition(
            PurchasesPermissions.SettingsManage,
            "Gestionar ajustes de compras",
            "Permite cambiar los ajustes de Compras.",
            "Compras",
            "medium",
            RequiredModules: [ModuleKeys.Purchases])
        {
            Shape = new("purchases.settings", "Ajustes de compras", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Purchases: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPurchasesModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPurchasesModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec 2026-11-17 (compras): sin estas políticas, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                PurchasesPermissions.OrderRead,
                policy => AddPermissionRequirement(policy, PurchasesPermissions.OrderRead))
            .AddPolicy(
                PurchasesPermissions.OrderManage,
                policy => AddPermissionRequirement(policy, PurchasesPermissions.OrderManage))
            .AddPolicy(
                PurchasesPermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, PurchasesPermissions.SettingsManage));
}
