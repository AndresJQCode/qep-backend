using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Pos en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class PosRegistration
{
    /// <summary>Casos de uso y validadores de Pos, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddPosModule(this IServiceCollection services)
    {
        // Pos (spec 2026-10-07). Registro a mano, uno por uno, como los demás: un handler olvidado
        // responde 500 y CompositionRootTests lo detecta.
        services.AddScoped<
            IQueryHandler<GetRegisterContextQuery, RegisterContextResponse>,
            GetRegisterContextHandler>();
        services.AddScoped<
            ICommandHandler<OpenCashSessionCommand, PosOpenSessionResponse>,
            OpenCashSessionHandler>();
        services.AddScoped<
            ICommandHandler<CloseCashSessionCommand, PosSessionSummaryResponse>,
            CloseCashSessionHandler>();
        services.AddScoped<
            IQueryHandler<SearchPosProductsQuery, PosPage<PosCatalogProductResponse>>,
            SearchPosProductsHandler>();
        services.AddScoped<IQueryHandler<ListPosCategoriesQuery, PosCategoriesResponse>, ListPosCategoriesHandler>();
        services.AddScoped<
            IQueryHandler<FindPosProductByCodeQuery, PosProductResponse>,
            FindPosProductByCodeHandler>();
        services.AddScoped<
            ICommandHandler<PreviewPosSaleCommand, PosPreviewResponse>,
            PreviewPosSaleHandler>();
        // El camino común de la venta, del mostrador y del cobro de una mesa (spec 911).
        services.AddScoped<PosSaleCheckout>();
        services.AddScoped<
            ICommandHandler<CreatePosSaleCommand, PosSaleCreation>,
            CreatePosSaleHandler>();
        services.AddScoped<
            IQueryHandler<GetPosSaleQuery, PosSaleResponse>,
            GetPosSaleHandler>();
        services.AddScoped<
            IQueryHandler<ListPosSalesQuery, PosPage<PosSaleListItemResponse>>,
            ListPosSalesHandler>();
        services.AddScoped<
            ICommandHandler<VoidPosSaleCommand, PosSaleResponse>,
            VoidPosSaleHandler>();
        services.AddScoped<
            IQueryHandler<ListCashSessionsQuery, PosPage<PosSessionSummaryResponse>>,
            ListCashSessionsHandler>();
        services.AddScoped<
            IQueryHandler<GetCashSessionQuery, PosSessionSummaryResponse>,
            GetCashSessionHandler>();
        services.AddScoped<
            IQueryHandler<SearchPosCustomersQuery, PosCustomerOptionsResponse>,
            SearchPosCustomersHandler>();
        services.AddScoped<
            ICommandHandler<CreatePosCustomerCommand, PosCustomerOptionResponse>,
            CreatePosCustomerHandler>();
        // Restaurante (spec 2026-12-30): mismo módulo, mismos validadores por ensamblado.
        services.AddScoped<TableCheckDetails>();
        services.AddScoped<ICommandHandler<ChargeTableCheckCommand, PosSaleCreation>, ChargeTableCheckHandler>();
        services.AddScoped<ICommandHandler<RequestTableCheckBillCommand, TableCheckDto>, RequestTableCheckBillHandler>();
        services.AddScoped<IQueryHandler<GetTableCheckSplitQuery, TableCheckSplitDto>, GetTableCheckSplitHandler>();
        services.AddScoped<IQueryHandler<GetFloorQuery, FloorDto>, GetFloorHandler>();
        services.AddScoped<ICommandHandler<ReplaceFloorLayoutCommand, FloorDto>, ReplaceFloorLayoutHandler>();
        services.AddScoped<ICommandHandler<OpenTableCheckCommand, TableCheckOpening>, OpenTableCheckHandler>();
        services.AddScoped<ICommandHandler<MoveTableCheckCommand, TableCheckDto>, MoveTableCheckHandler>();
        services.AddScoped<ICommandHandler<ReleaseTableCheckCommand, TableCheckDto>, ReleaseTableCheckHandler>();
        services.AddScoped<ICommandHandler<SendKitchenRoundCommand, KitchenRoundSending>, SendKitchenRoundHandler>();
        services.AddScoped<ICommandHandler<CancelCheckItemCommand, TableCheckDetailDto>, CancelCheckItemHandler>();
        services.AddScoped<IQueryHandler<GetTableCheckQuery, TableCheckDetailDto>, GetTableCheckHandler>();
        services.AddScoped<IQueryHandler<GetKitchenQuery, KitchenBoardDto>, GetKitchenHandler>();
        services.AddScoped<ICommandHandler<MarkCheckItemReadyCommand, KitchenTicketDto>, MarkCheckItemReadyHandler>();
        services.AddScoped<ICommandHandler<MarkCheckItemServedCommand, TableCheckDetailDto>, MarkCheckItemServedHandler>();
        services.AddScoped<IQueryHandler<GetRestaurantSettingsQuery, RestaurantSettingsDto>, GetRestaurantSettingsHandler>();
        services.AddScoped<
            ICommandHandler<UpdateRestaurantSettingsCommand, RestaurantSettingsDto>,
            UpdateRestaurantSettingsHandler>();
        services.AddScoped<
            IQueryHandler<SearchRestaurantProductsQuery, PosPage<PosCatalogProductResponse>>,
            SearchRestaurantProductsHandler>();
        services.AddScoped<
            IQueryHandler<ListRestaurantCategoriesQuery, PosCategoriesResponse>,
            ListRestaurantCategoriesHandler>();
        // Spec 980: el borrador de comanda con IA.
        services.AddScoped<IQueryHandler<GetRestaurantAiStatusQuery, RestaurantAiStatusDto>, GetRestaurantAiStatusHandler>();
        services.AddScoped<ICommandHandler<CreateRoundDraftCommand, RoundDraftDto>, CreateRoundDraftHandler>();
        services.AddValidatorsFromAssemblyContaining<OpenCashSessionValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Pos: conectan el módulo con otros módulos o con el host, que Pos no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddPosModuleAdapters(this IServiceCollection services)
    {
        // Pos (spec 2026-10-07): Catalog, Companies y Tenancy/Identity entran por adaptadores
        // (PosLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules).
        services.AddScoped<IPosProductLookup, PosProductLookup>();
        services.AddScoped<IPosVariantCostLookup, CatalogVariantCostLookup>();
        services.AddScoped<IPosCategoryLookup, PosCategoryLookup>();
        services.AddScoped<IPosCompanyLookup, PosCompanyLookup>();
        services.AddScoped<IPosCashierLookup, PosCashierLookup>();
        services.AddScoped<IPosCustomerLookup, PosCustomerLookup>();
        // Spec 909: el hub pregunta el permiso actual del miembro.
        services.AddScoped<IPosMemberPermissions, PosMemberPermissions>();
        // Spec 980: la IA del borrador de comanda entra por un puerto propio; Pos no referencia Ai.
        services.AddScoped<IRestaurantAiAnalyst, RestaurantAiAnalyst>();
        services.AddScoped<IRestaurantMenuReader, RestaurantMenuReader>();
        return services;
    }

    /// <summary>Los permisos de Pos, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddPosModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleRead,
            "Ver ventas y cierres de caja",
            "Permite consultar las ventas del punto de venta y los cierres de caja propios.",
            "Pos",
            "low",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleCreate,
            "Vender en caja",
            "Permite registrar ventas en el punto de venta con la caja propia abierta.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "create"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleCustomer,
            "Elegir o crear el cliente de una venta",
            "Permite buscar el cliente de una venta del punto de venta o darlo de alta rápida.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos, ModuleKeys.Customers])
        {
            Shape = new("pos.sale", "Ventas", "customer"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleDiscount,
            "Dar descuentos en caja",
            "Permite dar descuentos por línea y cobrar ventas en $0 en el punto de venta.",
            "Pos",
            "high",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "discount"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.SaleVoid,
            "Anular ventas de caja",
            "Permite anular, con un motivo, una venta cuya caja sigue abierta.",
            "Pos",
            "high",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.sale", "Ventas", "void"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.RegisterOperate,
            "Abrir y cerrar su caja",
            "Permite abrir y cerrar la caja propia del punto de venta.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.register", "Cajas", "operate"),
        });
        services.AddSingleton(new PermissionDefinition(
            PosPermissions.RegisterRead,
            "Ver todas las cajas y ventas",
            "Permite consultar las cajas y las ventas de todos los cajeros del tenant.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Pos])
        {
            Shape = new("pos.register", "Cajas", "read"),
        });
        // Restaurante (spec 2026-12-30): el código vive en Pos, así que la categoría es la misma (D-17).
        services.AddSingleton(new PermissionDefinition(
            RestaurantPermissions.TableRead,
            "Ver el salón",
            "Permite ver el salón, sus mesas y las cuentas abiertas.",
            "Pos",
            "low",
            RequiredModules: [ModuleKeys.Restaurant])
        {
            Shape = new("restaurant.table", "Mesas del restaurante", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            RestaurantPermissions.TableServe,
            "Atender mesas",
            "Permite abrir, mover y liberar la cuenta de una mesa, pedirla, enviar sus comandas y marcar lo entregado.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Restaurant])
        {
            Shape = new("restaurant.table", "Mesas del restaurante", "serve"),
        });
        services.AddSingleton(new PermissionDefinition(
            RestaurantPermissions.LayoutManage,
            "Armar el salón",
            "Permite cambiar las medidas, zonas, mesas y elementos del salón, qué categorías no pasan por cocina y la propina sugerida.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Restaurant])
        {
            Shape = new("restaurant.layout", "Salón del restaurante", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            RestaurantPermissions.KitchenOperate,
            "Trabajar en la cocina",
            "Permite trabajar las comandas en la cocina.",
            "Pos",
            "medium",
            RequiredModules: [ModuleKeys.Restaurant])
        {
            Shape = new("restaurant.kitchen", "Cocina del restaurante", "work"),
        });
        services.AddSingleton(new PermissionDefinition(
            RestaurantPermissions.ItemCancel,
            "Cancelar platos",
            "Permite cancelar, con un motivo, un plato ya enviado.",
            "Pos",
            "high",
            RequiredModules: [ModuleKeys.Restaurant])
        {
            Shape = new("restaurant.item", "Platos del restaurante", "cancel"),
        });
        return services;
    }

    /// <summary>Las políticas de Pos: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddPosModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddPosModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                PosPermissions.SaleRead,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleRead))
            .AddPolicy(
                PosPermissions.SaleCreate,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleCreate))
            .AddPolicy(
                PosPermissions.SaleCustomer,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleCustomer))
            .AddPolicy(
                PosPermissions.SaleVoid,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleVoid))
            .AddPolicy(
                PosPermissions.SaleDiscount,
                policy => AddPermissionRequirement(policy, PosPermissions.SaleDiscount))
            .AddPolicy(
                PosPermissions.RegisterOperate,
                policy => AddPermissionRequirement(policy, PosPermissions.RegisterOperate))
            .AddPolicy(
                PosPermissions.RegisterRead,
                policy => AddPermissionRequirement(policy, PosPermissions.RegisterRead))
            .AddPolicy(
                RestaurantPermissions.TableRead,
                policy => AddPermissionRequirement(policy, RestaurantPermissions.TableRead))
            .AddPolicy(
                RestaurantPermissions.TableServe,
                policy => AddPermissionRequirement(policy, RestaurantPermissions.TableServe))
            .AddPolicy(
                RestaurantPermissions.LayoutManage,
                policy => AddPermissionRequirement(policy, RestaurantPermissions.LayoutManage))
            .AddPolicy(
                RestaurantPermissions.KitchenOperate,
                policy => AddPermissionRequirement(policy, RestaurantPermissions.KitchenOperate))
            .AddPolicy(
                RestaurantPermissions.ItemCancel,
                policy => AddPermissionRequirement(policy, RestaurantPermissions.ItemCancel));
}
