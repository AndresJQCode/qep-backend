using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Integrations.Application;
using Modules.Integrations.Application.Shopify;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Integrations en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class IntegrationsRegistration
{
    /// <summary>Casos de uso y validadores de Integrations, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddIntegrationsModule(this IServiceCollection services)
    {
        // Integrations (spec 2026-10-08). A mano, como el resto: un handler que falte compila, mapea
        // su endpoint y falla recién en runtime con 500.
        services.AddScoped<
            IQueryHandler<GetIntegrationsCatalogQuery, IntegrationsCatalogResponse>,
            GetIntegrationsCatalogHandler>();
        services.AddScoped<
            IQueryHandler<ListConnectionsQuery, ConnectionsResponse>,
            ListConnectionsHandler>();
        services.AddScoped<
            IQueryHandler<GetConnectionQuery, ConnectionResponse>,
            GetConnectionHandler>();
        services.AddScoped<
            ICommandHandler<CreateConnectionCommand, ConnectionResponse>,
            CreateConnectionHandler>();
        services.AddScoped<
            ICommandHandler<UpdateConnectionCommand, ConnectionResponse>,
            UpdateConnectionHandler>();
        services.AddScoped<
            ICommandHandler<TestConnectionCommand, ConnectionResponse>,
            TestConnectionHandler>();
        services.AddScoped<
            ICommandHandler<PauseConnectionCommand, ConnectionResponse>,
            PauseConnectionHandler>();
        services.AddScoped<
            ICommandHandler<ResumeConnectionCommand, ConnectionResponse>,
            ResumeConnectionHandler>();
        services.AddScoped<
            ICommandHandler<DeleteConnectionCommand, bool>,
            DeleteConnectionHandler>();
        services.AddScoped<
            ICommandHandler<CompleteWhatsAppSignupCommand, ConnectionResponse>,
            CompleteWhatsAppSignupHandler>();
        // Integrations (spec 2026-10-14 §8.1): conectar Instagram con el code de Business Login. El validador entra con
        // AddValidatorsFromAssemblyContaining del módulo, más abajo.
        services.AddScoped<
            ICommandHandler<ConnectInstagramCommand, ConnectionResponse>,
            ConnectInstagramHandler>();
        // Integrations (spec 2026-10-15 §4.3): los dos inicios de la instalación de Shopify. Los validadores entran con
        // AddValidatorsFromAssemblyContaining del módulo, más abajo.
        services.AddScoped<
            ICommandHandler<StartShopifyInstallForTenantCommand, ShopifyAuthorizeResponse>,
            StartShopifyInstallForTenantHandler>();
        services.AddScoped<
            ICommandHandler<StartShopifyInstallCommand, ShopifyAuthorizeResponse>,
            StartShopifyInstallHandler>();
        // El canje del code y la lectura de la instalación (§4.3 pasos 4 y 5).
        services.AddScoped<
            ICommandHandler<CompleteShopifyInstallCommand, ShopifyInstallCompletedResponse>,
            CompleteShopifyInstallHandler>();
        services.AddScoped<
            IQueryHandler<GetShopifyInstallQuery, ShopifyInstallResponse>,
            GetShopifyInstallHandler>();
        // El enlace de la tienda al tenant elegido (§4.3 paso 6).
        services.AddScoped<
            ICommandHandler<LinkShopifyStoreCommand, ConnectionResponse>,
            LinkShopifyStoreHandler>();
        services.AddValidatorsFromAssemblyContaining<CreateConnectionValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Integrations: conectan el módulo con otros módulos o con el host, que Integrations no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddIntegrationsModuleAdapters(this IServiceCollection services)
    {
        // Plan 2026-11-12 (correcciones de la revisión): no se borra una conexión que atiende un bot. Integrations no ve Mensajería.
        services.AddScoped<IConnectionBotOccupancy, IntegrationsConnectionBotOccupancy>();
        // Spec 2026-12-15: ni una con facturas, que se consultan con ella. Integrations tampoco ve Facturación electrónica.
        services.AddScoped<IntegrationsConnectionInvoiceUsage>();
        services.AddScoped<IConnectionInvoiceUsage>(provider => provider.GetRequiredService<IntegrationsConnectionInvoiceUsage>());
        services.AddScoped<IConnectionIssuedInvoices>(provider => provider.GetRequiredService<IntegrationsConnectionInvoiceUsage>());
        services.AddScoped<IConnectionCredentialChangeGuard, SiigoCredentialChangeGuard>();

        // Integrations (P23): el nombre de quien creó la conexión sale de Tenancy e Identity.
        services.AddScoped<IConnectionAuthorNames, IntegrationsConnectionAuthorNames>();
        return services;
    }

    /// <summary>Los permisos de Integrations, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddIntegrationsModulePermissions(this IServiceCollection services)
    {

        // Spec 2026-10-08 (Integraciones), «Permisos»: núcleo, para que el enmascarado por módulos no
        // las toque. Gestionar es "high": cambia las credenciales con las que la empresa le habla a sus
        // clientes.
        services.AddSingleton(new PermissionDefinition(
            IntegrationsPermissions.ConnectionRead,
            "Ver integraciones",
            "Permite ver las conexiones del tenant con plataformas externas, sin sus credenciales.",
            "Integrations",
            "medium",
            RequiredModules: [])
        {
            Shape = new("integrations.connection", "Conexiones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            IntegrationsPermissions.ConnectionManage,
            "Gestionar integraciones",
            "Permite conectar, probar, pausar, reanudar y eliminar conexiones con plataformas externas y cambiar sus credenciales.",
            "Integrations",
            "high",
            RequiredModules: [])
        {
            Shape = new("integrations.connection", "Conexiones", "manage"),
        });
        return services;
    }

    /// <summary>Las políticas de Integrations: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddIntegrationsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddIntegrationsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                IntegrationsPermissions.ConnectionRead,
                policy => AddPermissionRequirement(policy, IntegrationsPermissions.ConnectionRead))
            .AddPolicy(
                IntegrationsPermissions.ConnectionManage,
                policy => AddPermissionRequirement(policy, IntegrationsPermissions.ConnectionManage));
}
