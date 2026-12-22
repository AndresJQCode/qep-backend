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
        // Tarjeta 617: la orden nace igual desde el alta y desde `draft-lines`; el alta de líneas al borrador. El validador entra con
        // AddValidatorsFromAssemblyContaining.
        services.AddScoped<Modules.Purchases.Application.PurchaseOrderCreator>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.AddDraftLineCommand, Modules.Purchases.Application.DraftLineDto>,
            Modules.Purchases.Application.AddDraftLineHandler>();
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
        // Tarjeta 611: el `ownProduct` de un vínculo se decide en un solo lugar (catálogo del mayorista, alta del vínculo).
        services.AddScoped<Modules.Purchases.Application.OwnProductResolver>();
        services.AddScoped<Modules.Purchases.Application.OwnCodeSuggester>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.LinkSupplierProductCommand, Modules.Purchases.Application.SupplierProductDto>,
            Modules.Purchases.Application.LinkSupplierProductHandler>();
        // Tarjeta 613: vincular una línea de una orden confirmada por el mayorista. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.LinkPurchaseOrderLineCommand, Modules.Purchases.Application.PurchaseOrderDetailDto>,
            Modules.Purchases.Application.LinkPurchaseOrderLineHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListLinkCandidatesQuery, Modules.Purchases.Application.LinkCandidatesDto>,
            Modules.Purchases.Application.ListLinkCandidatesHandler>();
        // Tarjeta 615: los proveedores de un producto. El lector los arma para el GET y también para las respuestas de las escrituras.
        services.AddScoped<Modules.Purchases.Application.ProductSuppliersReader>();
        // Tarjeta 619: lo recibido de cada proveedor se decide en un solo lugar; la ficha del producto y la revisión lo usan.
        services.AddScoped<Modules.Purchases.Application.ReceivedQuantityReader>();
        // Tarjeta 619: qué producto propio hay que revisar se decide en un solo lugar; la lista, `confirm` y `split` lo usan.
        services.AddScoped<Modules.Purchases.Application.ProductReviewReader>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListProductReviewsQuery, Modules.Purchases.Application.ProductReviewsResponse>,
            Modules.Purchases.Application.ListProductReviewsHandler>();
        // La transacción que comparten `confirm` y `split`: el único lugar que resuelve una revisión.
        services.AddScoped<Modules.Purchases.Application.ProductReviewResolver>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.ConfirmProductReviewCommand, bool>,
            Modules.Purchases.Application.ConfirmProductReviewHandler>();
        // El validador de `split` entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.SplitProductReviewCommand, bool>,
            Modules.Purchases.Application.SplitProductReviewHandler>();
        // Tarjeta 617: el costo de cada vínculo se decide en un solo lugar; la ficha del producto y la comparación lo usan.
        services.AddScoped<Modules.Purchases.Application.SupplierProductCostReader>();
        // Tarjetas 611 y 617: quién ve el existente propio se decide en un solo lugar; `link-candidates` y `offers` lo usan.
        services.AddScoped<Modules.Purchases.Application.VisibleStockReader>();
        // Tarjeta 617: el único que elige el vínculo de un proveedor para una variante y ordena las ofertas; `offers` y `draft-lines` lo usan.
        services.AddScoped<Modules.Purchases.Application.SupplierOffersReader>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListVariantOffersQuery, Modules.Purchases.Application.VariantOffersDto>,
            Modules.Purchases.Application.ListVariantOffersHandler>();
        // El único que decide el preferido automático (el primer vínculo de una variante): el alta, vincular una línea, completar un
        // pendiente al confirmar y el costo confirmado de una orden externa lo llaman.
        services.AddScoped<Modules.Purchases.Application.SupplierProductPreference>();
        // El costo confirmado de una orden externa va al vínculo: lo llaman los dos caminos que la confirman (a mano y al enviar).
        services.AddScoped<Modules.Purchases.Application.SupplierCostRecorder>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.UpdateSupplierProductCommand, Modules.Purchases.Application.ProductSuppliersDto>,
            Modules.Purchases.Application.UpdateSupplierProductHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.SetPreferredSupplierProductCommand, Modules.Purchases.Application.ProductSuppliersDto>,
            Modules.Purchases.Application.SetPreferredSupplierProductHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Purchases.Application.DeleteSupplierProductCommand, bool>,
            Modules.Purchases.Application.DeleteSupplierProductHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Purchases.Application.ListProductSuppliersQuery, Modules.Purchases.Application.ProductSuppliersDto>,
            Modules.Purchases.Application.ListProductSuppliersHandler>();
        services.AddScoped<Modules.Purchases.Application.CreatedProductImageCopier>();
        services.AddScoped<Modules.Purchases.Application.WholesaleOrderEventApplier>();
        services.AddScoped<Modules.Purchases.Application.WmsInboundClosedApplier>();
        services.AddValidatorsFromAssemblyContaining<Modules.Purchases.Application.CreatePurchaseOrderValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Purchases: conectan el módulo con otros módulos o con el host, que Purchases no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddPurchasesModuleAdapters(this IServiceCollection services)
    {
        // `purchases` (spec 2026-11-17): proveedor, variante y membresías son ids sueltos de otros módulos; Compras sólo declara
        // puertos y el composition root los cablea contra Suppliers, Catalog y Tenancy.
        services.AddScoped<Modules.Purchases.Application.IPurchasesSupplierLookup, PurchasesSupplierLookup>();
        services.AddScoped<Modules.Purchases.Application.IPurchaseOrderEmail, PurchaseOrderEmailSender>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesCatalogLookup, PurchasesCatalogLookup>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesMemberDirectory, PurchasesMemberDirectory>();
        // Spec WMS T3a §5.6.1: Compras sabe si el tenant recibe con el WMS leyendo wms.settings por nombre (sql-entre-modulos).
        services.AddScoped<Modules.Purchases.Application.IReceivingModeReader, PurchasesReceivingModeReader>();
        // Tarjeta 611: el existente propio de los candidatos para vincular, leído del WMS por nombre (sql-entre-modulos).
        services.AddScoped<Modules.Purchases.Application.IPurchasesStockReader, PurchasesStockReader>();
        // Tarjeta 615: lo que entró de cada proveedor, leído del ledger del WMS por nombre (sql-entre-modulos).
        services.AddScoped<Modules.Purchases.Application.IPurchasesReceiptsReader, PurchasesReceiptsReader>();
        // Tarjeta 619: qué órdenes ya empezaron su recepción en el WMS (tienen documento de entrada), con el candado de abrirlo.
        services.AddScoped<Modules.Purchases.Application.IStartedReceptions, PurchasesStartedReceptions>();
        // Mayorista fase 3: el catálogo del mayorista, su motor de pedidos (por un scope propio por llamada) y el catálogo propio
        // para la confirmación, enrolado en la transacción del inbox de Compras.
        services.AddScoped<Modules.Purchases.Application.IWholesaleCatalog, PurchasesWholesaleCatalog>();
        services.AddScoped<Modules.Purchases.Application.IWholesaleOrderIntake, PurchasesWholesaleOrderIntake>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesCatalogWriter, PurchasesCatalogWriter>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesProductImages, PurchasesProductImages>();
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
