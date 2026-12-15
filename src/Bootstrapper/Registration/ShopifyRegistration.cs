using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Modules.Shopify.Application;
using Modules.Shopify.Infrastructure;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Shopify en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class ShopifyRegistration
{
    /// <summary>Casos de uso y validadores de Shopify, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddShopifyModule(this IServiceCollection services)
    {
        services.AddScoped<ICommandHandler<ReceiveShopifyWebhookCommand, ShopifyWebhookReceipt>, ReceiveShopifyWebhookHandler>();
        // §5.3: «Sincronizar ahora» (quotations.order.manage, política ya registrada por Quotations) y la versión de la Admin API
        // de la conciliación, la misma Shopify:App:ApiVersion que usa Integrations para el enlace.
        services.AddScoped<ICommandHandler<SyncShopifyStoreCommand, ShopifySyncResult>, SyncShopifyStoreHandler>();
        // §6.1 y §7: la configuración de la tienda (integrations.connection.read|manage) y la bandeja
        // (quotations.order.read|manage); las cuatro políticas ya las registran Integrations y Quotations, sin permisos nuevos.
        services.AddScoped<IQueryHandler<ListShopifyStoresQuery, IReadOnlyList<ShopifyStoreSummaryDto>>, ListShopifyStoresHandler>();
        services.AddScoped<IQueryHandler<GetShopifyStoreQuery, ShopifyStoreDto>, GetShopifyStoreHandler>();
        services.AddScoped<IQueryHandler<GetShopifyDocumentSourcesQuery, ShopifyDocumentSourcesDto>, GetShopifyDocumentSourcesHandler>();
        services.AddScoped<ICommandHandler<UpdateShopifyStoreCommand, ShopifyStoreDto>, UpdateShopifyStoreHandler>();
        // Spec 2026-11-17 (onboarding) §4.1: el asistente de la tienda (integrations.connection.manage, política de Integrations).
        services.AddScoped<IQueryHandler<GetShopifySetupQuery, ShopifySetupDto>, GetShopifySetupHandler>();
        services.AddScoped<ICommandHandler<AssignShopifySetupCompanyCommand, ShopifySetupCompanyResultDto>, AssignShopifySetupCompanyHandler>();
        services.AddScoped<IQueryHandler<ListShopifyOrdersQuery, ShopifyOrderPageDto>, ListShopifyOrdersHandler>();
        services.AddScoped<IQueryHandler<GetShopifyOrdersSummaryQuery, ShopifyOrdersSummaryDto>, GetShopifyOrdersSummaryHandler>();
        services.AddScoped<ICommandHandler<RetryShopifyOrderCommand, ShopifyOrderRowDto>, RetryShopifyOrderHandler>();
        services.AddScoped<ICommandHandler<ReviewShopifyOrderWarningsCommand, ShopifyOrderRowDto>, ReviewShopifyOrderWarningsHandler>();
        services.AddValidatorsFromAssemblyContaining<UpdateShopifyStoreValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Shopify: conectan el módulo con otros módulos o con el host, que Shopify no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddShopifyModuleAdapters(this IServiceCollection services)
    {
        // §5.1: el webhook firmado. La firma usa el client secret de la app de Integrations por un puerto propio.
        services.AddSingleton<IShopifyAppSecret, ShopifyAppSecret>();
        services.AddScoped<ShopifyOrderRowMapper>();
        services.AddSingleton<IShopifyApiVersion, ShopifyApiVersion>();
        // §5.2 y §6.2: los puertos de Shopify hacia Integrations, Customers, Catalog, Geography, Quotations, Companies y
        // Tenancy/Identity (ShopifyPorts.cs). Shopify no referencia ninguno de esos módulos: el composition root los une. El
        // escritor de pedidos abre un scope propio por llamada (DiscardPendingChanges de Quotations).
        services.AddScoped<IShopifyConnectionDirectory, ShopifyConnectionDirectory>();
        services.AddScoped<IShopifyConnectionHealth, ShopifyConnectionHealth>();
        services.AddScoped<IShopifyCustomerDirectory, ShopifyCustomerDirectory>();
        services.AddScoped<IShopifyProductLookup, ShopifyProductLookup>();
        services.AddScoped<IShopifyGeographyLookup, ShopifyGeographyLookup>();
        // Spec 2026-10-26 §4.2: la ciudad que no casa va a la bandeja de Geography.
        services.AddScoped<IShopifyUnresolvedCityReporter, ShopifyUnresolvedCityReporter>();
        services.AddScoped<IShopifyShippingLookup, ShopifyShippingLookup>();
        services.AddScoped<IShopifyOrderWriter, ShopifyOrderWriter>();
        services.AddScoped<IShopifyMemberDirectory, ShopifyMemberDirectory>();
        services.AddScoped<IShopifyBillingAccounts, ShopifyBillingAccounts>();
        services.AddScoped<IShopifyOrderNumbers, ShopifyOrderNumbers>();
        services.AddScoped<IShopifyTenantConnections, ShopifyTenantConnections>();
        services.AddScoped<IShopifyStoreReferences, ShopifyStoreReferences>();
        // Spec 2026-11-17 §5.4: productos desde Shopify. El escritor enrola un CatalogDbContext de un scope hijo en la transacción
        // de Shopify; la imagen va por la subida de servidor de Storage, fuera de esa transacción; la reautorización es el inicio A
        // de la instalación de Integrations.
        services.AddScoped<IShopifyCatalogWriter, ShopifyCatalogWriter>();
        services.AddScoped<IShopifyProductImageStore, ShopifyProductImageStore>();
        services.AddScoped<IShopifyReauthorization, ShopifyReauthorization>();
        // Spec 2026-11-17 (onboarding) §4.2: el asistente crea la empresa con el caso de uso de Companies.
        services.AddScoped<IShopifySetupCompanies, ShopifySetupCompanies>();
        // §6.2: el importador y, con él, el procesador de entregas y su worker. Sin estas tres líneas el webhook
        // responde 200, encola y nadie procesa nunca; CompositionRootTests arma el contenedor con ValidateOnBuild y resuelve el
        // worker para que eso no pase en silencio.
        services.AddScoped<ShopifyCustomerResolver>();
        services.AddScoped<IShopifyOrderImporter, ShopifyOrderImporter>();
        // §6.3: pago y cancelación de los pedidos ya importados. Va antes de AddShopifyWebhookProcessing, que sólo
        // registra la reacción vacía si nadie registró otra (TryAdd).
        services.AddScoped<IShopifyOrderChangeReaction, ShopifyOrderChanges>();
        // Spec 2026-11-14 §3: las ediciones de Shopify sobre pedidos importados, con el mismo patrón (TryAdd en
        // AddShopifyWebhookProcessing). Los resolvedores de líneas y envío son los de la importación.
        services.AddScoped<ShopifyLineResolver>();
        services.AddScoped<ShopifyShippingResolver>();
        services.AddScoped<ShopifyEditPlanner>();
        services.AddScoped<ShopifyOrderEdits>();
        services.AddScoped<IShopifyOrderEditDetector>(provider => provider.GetRequiredService<ShopifyOrderEdits>());
        services.AddShopifyWebhookProcessing();
        services.AddShopifyWebhookWorker();
        // Spec 2026-10-26 D-C6: el consumidor de los eventos de sinónimos de Geography, que siembra los trabajos de corrección, y
        // el worker que los corrige, con sus dos puertos: el sinónimo de Geography y el escritor sobre Quotations y Customers (los
        // dos abren un scope propio por llamada).
        services.AddScoped<IShopifyCitySynonymLookup, ShopifyCitySynonymLookup>();
        services.AddScoped<IShopifyCityCorrectionWriter, ShopifyCityCorrectionWriter>();
        services.AddShopifyCityCorrections();
        // Spec 2026-11-24 §11.1.1: la dirección cambiada en «Editar pedido» (evento de Quotations en el outbox) se encola como
        // envío a Shopify.
        services.AddShopifyQuotationOrderEvents();
        services.AddScoped<ShopifyUnresolvedCityBackfill>();
        // §5.3: el cron de la conciliación, cada Shopify:Reconcile:IntervalMinutes.
        services.AddShopifyReconcileWorker();
        // Spec 2026-11-13: las asociaciones de líneas personalizadas (nombres de variantes de Catalog).
        services.AddShopifyCustomLineMappings();
        // Spec 2026-11-14 §6: la bandeja de cambios de Shopify (consultas, aceptar, rechazar y revisar).
        services.AddShopifyOrderEditDecisions();
        // Spec 2026-11-14 §5: el worker que manda a Shopify las correcciones (orderUpdate).
        services.AddShopifyOrderPushes();
        // Spec 2026-11-17 §5.2: la importación de productos (procesador, cola y worker), sobre los adaptadores de Catalog y Storage
        // registrados arriba.
        services.AddShopifyProductSync();
        return services;
    }
}
