using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Coordinadora.Application;
using Modules.Siigo.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using StorePermissions = Modules.Store.Application.StorePermissions;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Store en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class StoreRegistration
{
    /// <summary>Casos de uso y validadores de Store, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddStoreModule(this IServiceCollection services)
    {
        services.AddValidatorsFromAssemblyContaining<Modules.Store.Application.UpdateStoreSettingsValidator>();
        services.AddScoped<
            ICommandHandler<Modules.Store.Application.SubmitOrderRequestCommand, (Modules.Store.Application.PublicOrderRequestReceiptDto Receipt, bool Created)>,
            Modules.Store.Application.SubmitOrderRequestHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.GetPublicStoreQuery, Modules.Store.Application.PublicStoreDto>,
            Modules.Store.Application.GetPublicStoreHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.ListPublicCategoriesQuery, Modules.Store.Application.PublicCategoriesDto>,
            Modules.Store.Application.ListPublicCategoriesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.ListPublicProductsQuery, Modules.Store.Application.PublicProductsPageDto>,
            Modules.Store.Application.ListPublicProductsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.GetPublicProductQuery, Modules.Store.Application.PublicProductDto>,
            Modules.Store.Application.GetPublicProductHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.QuotePublicCartQuery, Modules.Store.Application.PublicCartQuoteDto>,
            Modules.Store.Application.QuotePublicCartHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.ListPublicDepartmentsQuery, Modules.Store.Application.PublicGeoListDto>,
            Modules.Store.Application.ListPublicDepartmentsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.ListPublicCitiesQuery, Modules.Store.Application.PublicGeoListDto>,
            Modules.Store.Application.ListPublicCitiesHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.GetStoreSettingsQuery, Modules.Store.Application.StoreSettingsDto>,
            Modules.Store.Application.GetStoreSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Store.Application.UpdateStoreSettingsCommand, Modules.Store.Application.StoreSettingsDto>,
            Modules.Store.Application.UpdateStoreSettingsHandler>();
        services.AddScoped<
            ICommandHandler<Modules.Store.Application.PublishStoreCommand, Modules.Store.Application.StoreSettingsDto>,
            Modules.Store.Application.PublishStoreHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.PreviewStoreColorsQuery, Modules.Store.Application.StoreColorPreviewDto>,
            Modules.Store.Application.PreviewStoreColorsHandler>();
        services.AddScoped<
            IQueryHandler<Modules.Store.Application.ListStoreBillingAccountsQuery, Modules.Store.Application.StoreBillingAccountListDto>,
            Modules.Store.Application.ListStoreBillingAccountsHandler>();
        return services;
    }

    /// <summary>Los permisos de Store, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddStoreModulePermissions(this IServiceCollection services)
    {
        // Spec de la tienda en línea (2026-11-03): con [store], ModuleEntitlementMask quita el permiso al apagar el módulo y el editor de
        // roles no lo ofrece. La bandeja no declara permiso nuevo: usa quotations.order.manage.
        services.AddSingleton(new PermissionDefinition(
            StorePermissions.SettingsManage,
            "Configurar la tienda en línea",
            "Permite publicar la tienda, cambiar su marca, contacto, monedas con sus cuentas y modo de precios.",
            "Tienda",
            "medium",
            RequiredModules: [ModuleKeys.Store])
        {
            Shape = new("store.settings", "Configuración de la tienda", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Store: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddStoreModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddStoreModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Spec de la tienda en línea: sin esta política, RequireAuthorization no resuelve y el síntoma es 500, no 403.
            .AddPolicy(
                StorePermissions.SettingsManage,
                policy => AddPermissionRequirement(policy, StorePermissions.SettingsManage));
}
