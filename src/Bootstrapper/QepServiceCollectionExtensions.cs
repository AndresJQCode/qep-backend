using Bootstrapper.ApiKeys;
using Bootstrapper.Authentication;
using Bootstrapper.Copilot;
using Bootstrapper.Deployment;
using Bootstrapper.Realtime;
using Bootstrapper.Seeding;
using Bootstrapper.Valkey;
using Bootstrapper.Valkey.LegalParameters;
using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;
using BuildingBlocks.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Modules.Ai.Application;
using Modules.Ai.Infrastructure;
using Modules.ApiAccess.Infrastructure;
using Modules.Audit.Infrastructure;
using Modules.Automations.Application;
using Modules.Automations.Application.Engine;
using Modules.Automations.Infrastructure;
using Modules.Automations.Infrastructure.Http;
using Modules.Buyers.Infrastructure;
using Modules.Catalog.Application;
using Modules.Catalog.Infrastructure;
using Modules.Companies.Application;
using Modules.Companies.Infrastructure;
using Modules.Coordinadora.Application;
using Modules.Coordinadora.Infrastructure;
using Modules.Customers.Application;
using Modules.Customers.Infrastructure;
using Modules.Geography.Application;
using Modules.Geography.Infrastructure;
using Modules.Hr.Application;
using Modules.Hr.Infrastructure;
using Modules.Identity.Infrastructure;
using Modules.Integrations.Application;
using Modules.Integrations.Infrastructure;
using Modules.Integrations.Infrastructure.ExternalApi;
using Modules.Loans.Infrastructure;
using Modules.Messaging.Application;
using Modules.Messaging.Infrastructure;
using Modules.Notifications.Infrastructure;
using Modules.Payroll.Application;
using Modules.Payroll.Infrastructure;
using Modules.Pipeline.Application;
using Modules.Pipeline.Infrastructure;
using Modules.Platform.Infrastructure;
using Modules.Pos.Application;
using Modules.Pos.Infrastructure;
using Modules.Purchases.Application;
using Modules.Purchases.Infrastructure;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure;
using Modules.Reporting.Application;
using Modules.Reporting.Infrastructure;
using Modules.Scheduling.Application;
using Modules.Scheduling.Infrastructure;
using Modules.ServiceContracts.Infrastructure;
using Modules.Shopify.Application;
using Modules.Shopify.Infrastructure;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Settings;
using Modules.Siigo.Infrastructure;
using Modules.Storage.Application;
using Modules.Storage.Infrastructure;
using Modules.Store.Infrastructure;
using Modules.Suppliers.Application;
using Modules.Suppliers.Infrastructure;
using Modules.Support.Infrastructure;
using Modules.Tenancy.Application;
using Modules.Tenancy.Infrastructure;
using Modules.Wholesale.Application;
using Modules.Wholesale.Infrastructure;
using Modules.Wms.Infrastructure;
using Bootstrapper.Registration;

namespace Bootstrapper;

public static class QepServiceCollectionExtensions
{
    public static IServiceCollection AddQepPlatform(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // El orden de este método importa y no es el de los módulos: el contenedor conserva el orden de registro de cada tipo de servicio, que es lo
        // que deciden IEnumerable<T>, «el último gana», TryAdd, el arranque de los IHostedService y los decoradores. Va por fases: el núcleo, los casos
        // de uso y validadores de cada módulo, la infraestructura de cada módulo, los adaptadores de Bootstrapper y la cola. Cada módulo registra lo
        // suyo en Registration/<Modulo>Registration.cs; mover una llamada de sitio cambia el arranque aunque compile.

        // Núcleo (lo que usan todos los módulos).
        services.AddPlatformCore(configuration);

        // A y B. Casos de uso y validadores de cada módulo, a mano: un caso de uso que se olvide compila y responde 500 (CompositionRootTests).
        services.AddTenancyModule();
        services.AddAuthorizationModule();
        services.AddStorageModule();
        services.AddCatalogModule();
        services.AddWholesaleModule();
        services.AddCompaniesModule();
        services.AddSuppliersModule();
        services.AddApiAccessModule();
        services.AddMessagingModuleApiScopes();
        services.AddServiceContractsModule();
        services.AddLoansModule();
        services.AddHrModule();
        services.AddPayrollModule();
        services.AddSchedulingModule();
        services.AddPurchasesModule();
        services.AddSupportModule();
        services.AddWmsModule();
        services.AddPosModule();
        services.AddCustomersModule();
        services.AddGeographyModule();
        services.AddQuotationsModule();
        services.AddPlatformModule();
        services.AddReportingModule();
        services.AddIntegrationsModule();
        services.AddMessagingModule();
        services.AddPipelineModule();
        services.AddAutomationsModule();
        services.AddStoreModule();
        services.AddIdentityModule();

        // C. La infraestructura de cada módulo. Los IHostedService de cada una arrancan en este orden.
        services.AddAuditInfrastructure(configuration);
        services.AddTenancyInfrastructure(configuration);
        services.AddIdentityInfrastructure(configuration);
        services.AddNotificationsInfrastructure(configuration);
        services.AddStorageInfrastructure(configuration);
        services.AddCatalogInfrastructure(configuration);
        services.AddCompaniesInfrastructure(configuration);
        services.AddSuppliersInfrastructure(configuration);
        services.AddApiAccessInfrastructure(configuration);
        services.AddServiceContractsInfrastructure(configuration);
        services.AddLoansInfrastructure(configuration);
        services.AddHrInfrastructure(configuration);
        // Después de AddHrInfrastructure y no en AddQepValkey: envuelve el ILegalParameterSource que ésta registra (spec 2026-11-22).
        services.AddLegalParameterCache(configuration);
        services.AddPayrollInfrastructure(configuration);
        services.AddSchedulingInfrastructure(configuration);
        services.AddPurchasesInfrastructure(configuration);
        services.AddWholesaleInfrastructure(configuration);
        services.AddSupportInfrastructure(configuration);
        services.AddStoreInfrastructure(configuration);
        services.AddBuyersInfrastructure(configuration);
        services.AddWmsInfrastructure(configuration);
        services.AddCustomersInfrastructure(configuration);
        services.AddGeographyInfrastructure(configuration);
        services.AddQuotationsInfrastructure(configuration);
        // Sin AddDbContext y sin inicializador de base: Reporting no tiene tablas propias, y hoy
        // no registra nada. Se llama igual para que el modulo se cablee como los demas.
        services.AddReportingInfrastructure(configuration);
        services.AddPlatformInfrastructure(configuration);

        // Pos (spec 2026-10-07): su único vecino directo es Tenancy; productos, empresas y
        // cajeros entran por adaptadores que se registran más abajo, con los demás.
        services.AddPosInfrastructure(configuration);

        // Integrations (spec 2026-10-08): núcleo, dueño de las conexiones del tenant con plataformas
        // externas. Sólo ve Tenancy; el nombre del autor de una conexión entra por un adaptador que se
        // registra más abajo, con los demás.
        services.AddIntegrationsInfrastructure(configuration);

        // Messaging (spec 2026-10-09): la bandeja de WhatsApp. Sólo ve Tenancy y Audit; conexiones,
        // clientes y almacenamiento entran por adaptadores que se registran más abajo.
        services.AddMessagingInfrastructure(configuration);

        // La presencia de la bandeja (IMessagingPresence, IMessagingPresenceReader) la registra AddQepValkey: con
        // Valkey:Areas:Presence es compartida entre pods, y apagada es el registro local de siempre.

        // Pipeline (spec 2026-10-13): el embudo de ventas. Sólo ve Tenancy (y Audit en Infrastructure); conversaciones,
        // clientes y nombres de miembros entran por adaptadores que se registran más abajo.
        services.AddPipelineInfrastructure(configuration);

        // Automations (spec 2026-10-21 §4.1): los chatbots. Sólo ve Tenancy (y Audit en Infrastructure); conversaciones, salida del
        // bot, conexiones y la «API externa» entran por adaptadores que se registran más abajo.
        services.AddAutomationsInfrastructure(configuration);
        // Spec 2026-10-29 §4.3: la ocupación neutral de las conexiones (messaging.connection_bots), sincronizada en la transacción del
        // chatbot. SQL entre esquemas: va acá, no en Automations.
        services.AddScoped<IChatbotConnectionSlots, ChatbotConnectionSlots>();

        // Ai (spec 2026-10-29 D-A1, plan 2026-11-12): los agentes IA. Sólo ve Tenancy; conversaciones, conexiones y datos de negocio
        // entran por adaptadores en Bootstrapper. A mano, como el resto: sin registro, 500 (CompositionRootTests).
        services.AddAiInfrastructure(configuration);
        services.AddAiModule();
        // Plan 2026-11-12, C-1: la clave de cada proveedor es su conexión en Integrations; Ai no la ve, así que el adaptador va acá.
        services.AddScoped<IAiProviderCredentials, AiProviderCredentials>();
        // Spec 2026-10-29 §8.3: las fuentes de las herramientas de lectura y las respuestas rápidas, por adaptadores sobre Catalog,
        // Quotations y Mensajería (Ai no ve ninguno de los tres).
        services.AddScoped<IAiCatalogSearch, AiCatalogSearch>();
        // Spec 2026-11-17 (copiloto) D-C3: las herramientas del copiloto corren como el miembro, sobre las consultas de otros módulos.
        services.AddCopilotTools();
        services.AddScoped<IAiOrderStatusReader, AiOrderStatusReader>();
        services.AddScoped<IAiQuickReplies, AiQuickReplies>();
        // Spec 2026-10-29 §8.3 y P-4: create_quotation_draft escribe en Quotations y valida la asesora del agente, por adaptadores.
        services.AddScoped<IAiQuotationDrafts, AiQuotationDrafts>();
        // Spec 2026-11-23 §7.2: la Agenda del agente; Ai no referencia Scheduling, Mensajería ni Clientes.
        services.AddScoped<IAiScheduling, AiScheduling>();
        services.AddScoped<IAiQuotationAdvisors, AiQuotationAdvisors>();
        // Plan 2026-11-17 A3: las cuentas de cobro del editor del agente, con la regla de la tienda (ActiveBillingAccountOptions).
        services.AddScoped<IAiQuotationBillingAccounts, AiQuotationBillingAccounts>();
        // Spec 2026-10-29 D-A3 y §4.3: conexiones, miembros y la ocupación neutral, por adaptadores (Ai no ve Mensajería).
        services.AddScoped<IAiConnections, AiConnections>();
        services.AddScoped<IAiMembers, AiMembers>();
        // Spec 2026-11-17 (copiloto) D-C12, plan C3.4: nombres por id de usuario para el consumo por miembro y el contexto volátil.
        services.AddScoped<ICopilotMemberNames, CopilotMemberNames>();
        services.AddScoped<IAgentConnectionSlots, AgentConnectionSlots>();
        // Spec 2026-11-17 D-B18: qué chatbots publicados usan cada agente (SQL sobre automations; Ai no ve Automations).
        services.AddScoped<IAiChatbotUsage, AiChatbotUsage>();
        services.AddScoped<IAiChatbotNames, AiChatbotNames>();
        // Spec 2026-11-17 §6.5: el barrido de delegaciones huérfanas de Mensajería, que corre el worker de Ai.
        services.AddScoped<IAiDelegationSweep, AiDelegationSweep>();
        // Spec 2026-10-29 §6.1–§6.6 (plan 2026-11-12, Tarea 7): la cola, la conversación, el envío y el horario de los agentes en canales
        // reales, por adaptadores sobre Mensajería.
        services.AddScoped<IAiInbox, AiInbox>();
        services.AddScoped<IAiConversations, AiConversations>();
        services.AddScoped<IAiBotOutbound, AiBotOutbound>();
        services.AddScoped<IAiBusinessHours, AiBusinessHours>();
        // Plan 2026-11-12 (correcciones de la revisión): no se borra una conexión que atiende un bot. Integrations no ve Mensajería.
        services.AddScoped<IConnectionBotOccupancy, IntegrationsConnectionBotOccupancy>();

        // Shopify (spec 2026-10-15): el espejo de pedidos de las tiendas. Sólo ve Tenancy (y Audit para su auditoría atómica);
        // conexiones, clientes, productos, ciudades y pedidos entran por adaptadores que se registran más abajo.
        services.AddShopifyInfrastructure(configuration);

        // Siigo (spec 2026-11-18): la factura electrónica de un pedido en Siigo. Sólo ve Tenancy (y Audit para su auditoría
        // atómica); conexión, pedido, cliente, producto, ciudad y empresa entran por adaptadores que llegan con cada caso de uso.
        services.AddSiigoInfrastructure(configuration);
        services.AddSiigoModule();
        services.AddScoped<ISiigoMemberDirectory, SiigoMemberDirectory>();
        services.AddScoped<ISiigoVariantCatalog, SiigoVariantCatalog>();
        services.AddScoped<ISiigoConnectionDirectory, SiigoConnectionDirectory>();
        // Tarjeta 0pQhlDt5: editar la conexión con las credenciales de otra cuenta de Siigo. Siigo compara y borra su configuración;
        // el adaptador de Bootstrapper une las dos bases en una transacción (Integrations no ve Siigo).
        services.AddScoped<ISiigoAccountChange, SiigoAccountChange>();
        services.AddScoped<IConnectionCredentialChangeGuard, SiigoCredentialChangeGuard>();
        services.AddScoped<ISiigoCompanyDirectory, SiigoCompanyDirectory>();
        services.AddScoped<ISiigoTaxRateDirectory, SiigoTaxRateDirectory>();
        // Spec 2026-11-18 §5.5: el pedido para el armador de la factura, con la ciudad en códigos DANE.
        services.AddScoped<ISiigoGeographyLookup, SiigoGeographyLookup>();
        services.AddScoped<ISiigoOrderSource, SiigoOrderSource>();
        // Spec 2026-11-26: anotar en la bandeja del operador la ciudad del exterior sin vincular. Escribe; sólo la vista previa y la
        // emisión lo reciben (la disponibilidad no).
        services.AddScoped<ISiigoForeignCityInbox, SiigoForeignCityInbox>();
        // Spec 2026-11-21: enviar el PDF de la factura por WhatsApp. Siigo no ve Quotations: el puerto reenvía a su fachada.
        services.AddScoped<ISiigoInvoiceWhatsApp, SiigoInvoiceWhatsApp>();
        services.AddScoped<ISiigoBatchItemInvoker, SiigoBatchItemInvoker>();

        // Coordinadora (spec 2026-11-21): la guía de un pedido. Sólo ve Tenancy (y Audit para su auditoría propia); la conexión
        // (Integrations), el pedido (Quotations) y la ciudad (Geography) entran por los puertos de CoordinadoraPorts.cs, cuyos adaptadores
        // viven en CoordinadoraAdapters.cs (CoordinadoraLayerTests). Sin hosted services ni singletons con estado.
        services.AddCoordinadoraInfrastructure(configuration);
        services.AddScoped<ICoordinadoraConnectionDirectory, CoordinadoraConnectionDirectory>();
        services.AddScoped<ICoordinadoraGeographyLookup, CoordinadoraGeographyLookup>();
        services.AddScoped<ICoordinadoraOrderSource, CoordinadoraOrderSource>();
        services.AddCoordinadoraModule();
        // §5.1: el webhook firmado. La firma usa el client secret de la app de Integrations por un puerto propio.
        services.AddSingleton<IShopifyAppSecret, ShopifyAppSecret>();
        services.AddShopifyModule();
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
        // Spec 2026-11-24 §11.1.4: la otra dirección, Quotations → Shopify: «Editar pedido» pregunta si Shopify puede recibir la
        // dirección antes de guardarla.
        services.AddScoped<IExternalOrderDeliveryCheck, ExternalOrderDeliveryCheck>();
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
        // Spec 2026-10-26 D-C3b: lo que la consola de ciudades lee de pedidos, clientes, huellas, tenants y usuarios, que
        // Geography no referencia. Scoped como el GeographyDbContext sobre el que corre.
        services.AddScoped<ICityCorrectionInsights, CityCorrectionInsights>();
        // Lo que la consola le hace a lo de Shopify: reintentar los trabajos fallidos de un sinónimo y recorrer la historia previa
        // (D-C12, S6). Los dos puertos son de Geography y Geography no referencia Shopify.
        services.AddScoped<ICityCorrectionJobs, CityCorrectionJobsAdapter>();
        services.AddScoped<ShopifyUnresolvedCityBackfill>();
        services.AddScoped<IHistoricalCityBackfill, HistoricalCityBackfillAdapter>();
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

        // CAT-05 — el único punto donde `catalog` y `storage` se tocan, y es acá a propósito:
        // ningún módulo referencia al otro, el composition root los cablea. Va después de los
        // dos AddXInfrastructure porque el adaptador depende de servicios que ellos registran.
        services.AddScoped<IProductImageLookup, ProductImageLookup>();
        // Variantes: «¿alguna línea vende esta variante?» mira Quotations y Pos, que
        // Catalog no referencia. Scoped como el CatalogDbContext sobre el que corre, para que la
        // consulta comparta la transacción del PUT.
        services.AddScoped<IVariantUsageChecker, CatalogVariantUsageChecker>();
        services.AddScoped<IVariantWmsUsageChecker, CatalogVariantUsageChecker>();
        // Productos desde Shopify (spec 2026-11-17 §5.4): el camino de sistema de Catalog, sin miembro. Scoped como el
        // CatalogDbContext sobre el que guarda, para que el adaptador de Shopify lo enrole en su transacción.
        services.AddScoped<IExternalProductWriter, ExternalProductWriter>();
        // Borrado de producto (spec 2026-11-08): congelar y quitar las líneas de Quotations y las de las solicitudes
        // nuevas de la tienda, que Catalog no referencia. Scoped como el CatalogDbContext sobre el que corre, para que
        // todo comparta la transacción del DELETE.
        services.AddScoped<IProductDeletionCleanup, CatalogProductDeletionCleanup>();
        // Fusión de clientes (spec 2026-10-24 §4): mover las referencias de Quotations, Pos, Pipeline, Messaging y
        // Shopify, que Customers no referencia. Scoped como el CustomersDbContext sobre el que corre, para que los UPDATE
        // compartan la transacción de la fusión.
        services.AddScoped<ICustomerMergeReferences, CustomerMergeReferences>();
        // Borrado de clientes (spec 2026-11-10 §4.2 y §4.3): los bloqueos y la limpieza en los otros módulos. Scoped como el
        // CustomersDbContext sobre el que corre, para que todo quede en la transacción del lote.
        services.AddScoped<ICustomerDeletionReferences, CustomerDeletionReferences>();

        services.AddScoped<IProductExportStorage, ProductExportStorage>();

        // Pos (spec 2026-10-07): Catalog, Companies y Tenancy/Identity entran por adaptadores
        // (PosLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules).
        services.AddScoped<IPosProductLookup, PosProductLookup>();
        services.AddScoped<IPosVariantCostLookup, CatalogVariantCostLookup>();
        // El pedido congela el mismo costo con su propio puerto (spec costo de producto §4.3); mismo adaptador.
        services.AddScoped<IOrderVariantCostLookup, CatalogVariantCostLookup>();
        services.AddScoped<IPosCategoryLookup, PosCategoryLookup>();
        services.AddScoped<IPosCompanyLookup, PosCompanyLookup>();
        // Hr: la empresa empleadora y la sede entran por su propio puerto (HrLayerTests.NoHrLayerReferencesCompanies).
        services.AddScoped<Modules.Hr.Application.IHrCompanyLookup, HrCompanyLookup>();
        // Payroll lee los valores legales de Hr por su propio puerto (PayrollLayerTests.NoPayrollLayerReferencesHr).
        services.AddScoped<Modules.Payroll.Application.IPayrollLegalValues, PayrollLegalValues>();
        // La consola de valores legales de Hr sabe qué nóminas ya se calcularon por este puerto (PayrollLayerTests.NoPayrollLayerReferencesHr):
        // Payroll expone sus períodos calculados y este adaptador los traduce al puerto de Hr.
        services.AddScoped<Modules.Hr.Application.ILegalParameterUsage, LegalParameterUsage>();
        // Editar y eliminar registros de cargo y lugar mira las nóminas congeladas del empleado por este puerto (spec 2026-11-26).
        services.AddScoped<Modules.Hr.Application.IFrozenPayrollPeriods, FrozenPayrollPeriods>();
        // Borrar un empleado mira si Payroll guarda algo de él por este puerto (ausencias, vacaciones, conceptos recurrentes,
        // novedades, notas y resultados; A-5, spec 2026-12-03 de ausencias, y spec 2026-12-11).
        services.AddScoped<Modules.Hr.Application.IEmployeePayrollRecords, EmployeePayrollRecords>();
        // Empresas, empleados y contratos de Hr, y el nombre de quien actúa, también por puertos propios de Payroll.
        services.AddScoped<Modules.Payroll.Application.IPayrollHrDirectory, PayrollHrDirectory>();
        services.AddScoped<Modules.Payroll.Application.IPayrollHolidayCalendar, PayrollHolidayCalendar>();
        services.AddScoped<Modules.Payroll.Application.IPayrollMemberDirectory, PayrollMemberDirectory>();
        services.AddScoped<IPosCashierLookup, PosCashierLookup>();
        services.AddScoped<IPosCustomerLookup, PosCustomerLookup>();

        // Integrations (P23): el nombre de quien creó la conexión sale de Tenancy e Identity.
        services.AddScoped<IConnectionAuthorNames, IntegrationsConnectionAuthorNames>();

        // Messaging (spec 2026-10-09 §6.4): conexiones de WhatsApp por Integrations. El único punto donde
        // los dos módulos se tocan.
        services.AddScoped<IMessagingConnectionDirectory, MessagingConnectionDirectory>();
        // Messaging (spec 2026-10-09 §6.4): clientes por teléfono y nombres de miembros, por adaptadores.
        services.AddScoped<IMessagingCustomerDirectory, MessagingCustomerDirectory>();
        services.AddSingleton<IDialablePhoneNumbers, DialablePhoneNumbers>();
        services.AddScoped<IMessagingMemberNames, MessagingMemberNames>();
        // Spec 2026-11-22: la campana de avisos. Los nombres se resuelven al leer, con la regla de Mensajería.
        services.AddScoped<Modules.Notifications.Application.IInAppNotificationNames, InAppNotificationNames>();
        // Spec 2026-11-22 D-1: the task notice worker asks whether the member has QEP open (the app hub's presence).
        services.AddScoped<Modules.Notifications.Application.ITaskNoticePresence, TaskNoticePresence>();
        // Spec WMS 2026-11-28 §4.6: the push re-checks the membership and the wms module right before sending.
        services.AddScoped<Modules.Notifications.Application.IPushRecipientGate, PushRecipientGate>();
        // Task-notices spec 2026-11-22 §5.4: the escalation reads the ticket (Support), the recipient (Tenancy, HR, Identity) and sends
        // the WhatsApp template (Messaging) only through these narrow ports.
        services.AddScoped<Modules.Notifications.Application.ITaskNoticeState, TaskNoticeState>();
        services.AddScoped<Modules.Notifications.Application.ITaskNoticeRecipients, TaskNoticeRecipients>();
        services.AddScoped<Modules.Notifications.Application.ITaskNoticeWhatsApp, TaskNoticeWhatsAppSender>();
        // HR birthday notices spec 2026-11-26 §5.3: the WhatsApp digest, through the approved HrBirthdayNotice template of Messaging.
        services.AddScoped<Modules.Notifications.Application.IHrBirthdayWhatsApp, HrBirthdayWhatsAppSender>();
        // The digest names employees: the worker re-checks the manager still holds hr.employee.read right before sending.
        services.AddScoped<Modules.Notifications.Application.IHrBirthdayAccess, HrBirthdayAccess>();
        services.AddNotificationsModule();
        // Spec 2026-10-21 D-I3: el nombre de los chatbots que firman mensajes, leído de Automations.
        services.AddScoped<IAutomationsChatbotNames, AutomationsChatbotNames>();
        // Soporte fase 2: el número de los tickets que nombran los eventos del hilo, leído de Soporte.
        services.AddScoped<IMessagingTicketNames, MessagingTicketNames>();
        // Spec 2026-10-31: iniciar el asistente desde el hilo; la decisión es de Automations (ManualRunStarter).
        services.AddScoped<IAutomationManualStart, AutomationManualStart>();
        // Spec 2026-10-21 §5.5: «Datos capturados» del asesor, leído de la corrida más reciente de Automations.
        services.AddScoped<IConversationAutomationDetails, AutomationConversationDetails>();
        // Spec 2026-10-21 §5.3: lo que Automations necesita de Mensajería e Integrations, por adaptadores.
        services.AddScoped<IAutomationConnections, AutomationConnections>();
        services.AddScoped<IAutomationExternalApis, AutomationExternalApis>();
        // Spec 2026-10-25 D-5: los miembros que pueden responder, los mismos que ofrece «Transferir».
        services.AddScoped<IAutomationMembers, AutomationMembers>();
        // Spec 2026-11-17 §5.2: los agentes de IA del tenant para el bloque «Agente IA», leídos de Ai.
        services.AddScoped<IAutomationsAgentDirectory, AutomationsAgentDirectory>();
        // Spec 2026-11-19 (chatbot CRM action): the tags and open stages for the «Acción de CRM» block, read from Customers and Pipeline.
        services.AddScoped<IAutomationsCrmDirectory, AutomationsCrmDirectory>();
        // Spec 2026-10-26 D-5, D-7 y D-10: la autorización de datos del cliente de la conversación, en Customers.
        services.AddScoped<IAutomationDataConsents, AutomationDataConsents>();
        // Spec 2026-11-19 (chatbot CRM action): the conversation's customer, shared with «Política de datos», and the «Acción de CRM»
        // block over Customers and Pipeline as the system.
        services.AddScoped<ConversationCustomerResolver>();
        services.AddScoped<IAutomationCrm, AutomationCrm>();
        services.AddScoped<IAutomationBusinessHours, AutomationBusinessHours>();
        // Spec 2026-10-21 D-H2, D-H5 y fallo P2-R31: el cliente del bloque HTTP va acá y no en AddAutomationsInfrastructure porque su handler
        // primario (anti-SSRF: sin redirecciones, sin proxy, ConnectCallback que rechaza rangos internos) es de Integrations.Infrastructure.
        // Sin loggers: el de HttpClient registraría la URL con la query del cliente. CompositionRootTests lo amarra.
        services.AddSingleton<IExternalApiUrlPolicy, AutomationExternalApiUrlPolicy>();
        services.AddHttpClient(HttpBlockExecutor.HttpClientName, HttpBlockExecutor.ConfigureClient)
            .ConfigurePrimaryHttpMessageHandler(() =>
            {
                // Spec 2026-11-03 D-8: el pool va acá y no en CreateHandler, que también usa el probador de la conexión, una llamada suelta.
                var handler = ExternalApiUrlPolicy.CreateHandler();
                handler.PooledConnectionIdleTimeout = HttpBlockExecutor.PooledConnectionIdleTimeout;
                handler.PooledConnectionLifetime = HttpBlockExecutor.PooledConnectionLifetime;
                return handler;
            })
            .RemoveAllLoggers();
        // Spec 2026-10-21 §5.3, D-M5 y D-M14: los puertos del motor sobre la cola, la conversación, la salida del bot y los medios de
        // Mensajería, y el nombre de la empresa por Tenancy.
        services.AddScoped<IAutomationInboundQueue, AutomationInboundQueue>();
        services.AddScoped<IAutomationConversations, AutomationConversations>();
        services.AddScoped<IAutomationMessenger, AutomationMessenger>();
        services.AddScoped<IAutomationMedia, AutomationMedia>();
        services.AddScoped<IAutomationTenantNames, AutomationTenantNames>();
        // Spec 2026-10-21 §5.2: una unidad del motor por fila del inbox, en el scope que abre AutomationInboxWorker.
        services.AddScoped<RunEffects>();
        // Spec 2026-10-25 D-E5: el parámetro es opcional en RunProcessor; sin este registro el contenedor lo arma sin registro de unidades
        // y nada se pone rojo. CompositionRootTests lo amarra.
        services.AddScoped<RunUnitWriter>();
        services.AddScoped<RunProcessor>();
        services.AddScoped<ManualRunStarter>();
        // Spec 2026-10-21 §8: el simulador usa el mismo ejecutor HTTP y el mismo puerto de horario que el motor.
        services.AddScoped<SimulationRunner>();
        // Spec 2026-10-12 §3.3 (D-Q5): el nombre del tenant para las variables de las respuestas rápidas, por Tenancy.
        services.AddScoped<IMessagingTenantNames, MessagingTenantNames>();
        // Spec 2026-10-11 §4.2: el autor de una nota de cliente (usuario, no membresía) con su nombre visible.
        services.AddScoped<ICustomerAuthorNames, CustomersAuthorNames>();
        // Spec 2026-10-26 D-5 (medium): la conversación por la que se revoca la autorización de datos, por Mensajería.
        services.AddScoped<ICustomerConversations, CustomersConversations>();
        // Spec 2026-10-10 §6.1.3: quién puede responder, por Tenancy, Identity y Authorization.
        services.AddScoped<IMessagingAssignees, MessagingAssignees>();
        // Messaging (spec 2026-10-09 §6.4 y §8.6): la copia de los medios entrantes, en el bucket privado de Storage.
        services.AddScoped<IMessagingMediaStore, MessagingMediaStore>();
        // Messaging-media-reply: el staging de los adjuntos del asesor (R1, R13) en el mismo bucket privado y el compresor de
        // imágenes (R12); el compresor no guarda estado y es singleton.
        services.AddScoped<IMessagingUploadStaging, MessagingUploadStaging>();
        services.AddSingleton<IMessagingImageCompressor, MessagingImageCompressor>();
        // Pipeline (spec 2026-10-13 D9): conversaciones por el DbContext de Messaging, clientes por Customers y nombres de
        // miembros con el mismo adaptador que Messaging (una sola copia de «DisplayName ?? correo»). El único punto donde Pipeline
        // toca esos módulos.
        services.AddScoped<IPipelineConversationDirectory, PipelineConversationDirectory>();
        services.AddScoped<IPipelineCustomerDirectory, PipelineCustomerDirectory>();
        services.AddScoped<IPipelineMemberNames, MessagingMemberNames>();
        // Quién puede ser dueño de un negocio: sólo membresías Active (los nombres de arriba son sólo para mostrar).
        services.AddScoped<IPipelineActiveMembers, PipelineActiveMembers>();
        // Observabilidad fase 2: profundidad y edad de las seis colas, para el muestreador (SQL crudo por nombre).
        services.AddScoped<Observability.IQueueMetricsSource, Observability.QueueMetricsSource>();
        // El muestreador y sus gauges son singleton; IClock está registrado scoped, así que los gauges llevan su propio reloj (SystemClock
        // no guarda estado) y el IMeterFactory es el del host, el mismo que lee el exportador.
        services.AddSingleton(provider => new Observability.QueueGauges(
            provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), new BuildingBlocks.Infrastructure.SystemClock()));
        // Spec 2026-11-16: la hora del último webhook de Meta, en la misma vuelta del muestreador.
        services.AddScoped<Observability.IWebhookArrivalSource, Observability.WebhookArrivalSource>();
        services.AddSingleton(provider => new Observability.WebhookArrivalGauge(
            provider.GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>(), new BuildingBlocks.Infrastructure.SystemClock()));
        services.AddHostedService<Observability.QueueSamplerWorker>();

        // Registro de llamadas a la API externa: el middleware encola y el escritor inserta, para que la base no demore una respuesta.
        services.AddSingleton<ExternalApiCallLogChannel>();
        services.AddHostedService<ExternalApiCallLogWriter>();

        // Mismo patrón (CAT-05) entre `customers` y `geography`: ninguno de los dos referencia al
        // otro — CustomersLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules lo
        // impide a propósito — y el composition root cablea el puerto que declara `customers`
        // contra los repositorios que ya registró AddGeographyInfrastructure.
        services.AddScoped<ICustomerGeographyLookup, CustomerGeographyLookup>();

        // Y el mismo patrón entre `customers` y `storage`, para dejar el Excel exportado en el
        // bucket y firmar su enlace de descarga.
        services.AddScoped<ICustomerExportStorage, CustomerExportStorage>();

        // Y entre `suppliers` y `storage`, con el mismo adaptador para su exportación.
        services.AddScoped<ISupplierExportStorage, SupplierExportStorage>();
        services.AddScoped<Modules.Wms.Application.IWmsExportStorage, WmsExportStorage>();

        // Y entre `quotations` y `storage`, para el Excel de las exportaciones asíncronas.
        services.AddScoped<IExportFileStorage, ExportFileStorage>();
        services.AddScoped<IQuotationPdfStorage, QuotationPdfStorage>();
        services.AddScoped<IQuotationPdfProvider, QuotationPdfProvider>();
        services.AddScoped<IOrderPdfProvider, OrderPdfProvider>();

        // Decisión 9 del spec 2026-09-19: el PDF lee el logo del tenant por Tenancy (el
        // LogoFileId vigente) y Storage (los bytes del original privado).
        services.AddScoped<IQuotationLogoLookup, QuotationTenantLogoLookup>();

        // Decisión 4 del spec 2026-09-19: publica/despublica el logo del tenant sobre Storage sin
        // pasar por sus handlers ni sus permisos.
        services.AddScoped<ITenantLogoStorage, TenantLogoStorage>();

        // Spec 2026-11-17: la imagen del encabezado de plantilla sobre Storage, con el mismo criterio que el logo: sin pasar por los
        // handlers de Storage ni por sus permisos (la autoriza messaging.template.manage).
        services.AddScoped<IMessagingTemplateImageStore, MessagingTemplateImageStore>();
        // Spec 2026-11-18: el archivo de un bloque «Mensaje» de chatbot. La política es la columna WhatsApp de Mensajería, el archivo vive en
        // Storage (dueño ChatbotMedia, sin pasar por sus handlers ni sus permisos: lo autoriza automations.chatbot.manage) y Storage lo
        // revisa y comprime con el sniffer y el compresor de Mensajería.
        services.AddScoped<IChatbotMediaPolicy, ChatbotMediaPolicy>();
        services.AddScoped<IChatbotMediaStore, ChatbotMediaStore>();
        services.AddScoped<IChatbotMediaProcessing, ChatbotMediaProcessing>();
        // Y al revés, para el barrido diario de Storage: qué imágenes de encabezado usa todavía una plantilla.
        services.AddScoped<ITemplateImageReferences, TemplateImageReferences>();
        // Y los archivos de chatbot (spec 2026-11-18): en uso mientras los nombre un chatbot, una versión, una plantilla guardada o un
        // mensaje de la bandeja.
        services.AddScoped<IChatbotMediaReferences, ChatbotMediaReferences>();
        // Y los PDF de empleados (spec 2026-11-26): en uso mientras los nombre una de las cinco tablas de Hr del tenant. Es obligatorio
        // para la purga de Storage (HrDocumentPurge): sin él, el contenedor no se arma y nada se borra.
        services.AddScoped<IHrDocumentReferences, HrDocumentReferences>();
        // Spec 2026-11-20: el PDF de un contrato o de un registro de RRHH sobre Storage (dueño HrDocument, sin pasar por sus handlers ni
        // sus permisos: lo autoriza hr.contract.manage). Hr no referencia Storage (HrLayerTests).
        services.AddScoped<Modules.Hr.Application.IHrDocumentStore, HrDocumentStore>();

        // Mismo patrón (CAT-05) entre `companies` y `geography`: ninguno de los dos referencia al
        // otro, y el composition root cablea el puerto que declara `companies` contra los
        // repositorios que ya registró AddGeographyInfrastructure.
        services.AddScoped<ICompanyGeographyLookup, CompanyGeographyLookup>();

        // Hr: ciudades y países de Geography por su puerto (HrLayerTests.NoHrLayerReferencesGeography).
        services.AddScoped<Modules.Hr.Application.IHrGeographyLookup, HrGeographyLookup>();
        // Hr: las membresías (la persona de un empleado y el actor del historial) por su propio puerto.
        services.AddScoped<Modules.Hr.Application.IHrMemberDirectory, HrMemberDirectory>();
        // Hr, birthday notices: the WhatsApp connections of the tenant and whether a manager has phone and email, by their own ports.
        services.AddScoped<Modules.Hr.Application.BirthdayNotices.IHrWhatsAppConnections, HrWhatsAppConnections>();
        services.AddScoped<Modules.Hr.Application.BirthdayNotices.IHrMemberContacts, HrMemberContacts>();
        services.AddScoped<Modules.Hr.Application.MedicalExams.IHrBusinessCalendar, HrBusinessCalendarSource>();
        // Scheduling: las membresías (el vínculo de un recurso y el alcance de quien no ve todas las agendas) y el nombre del tenant, por sus puertos.
        services.AddScoped<ISchedulingMemberDirectory, SchedulingMemberDirectory>();
        services.AddScoped<ISchedulingTenantDirectory, SchedulingTenantDirectory>();
        // La Agenda busca y da de alta al cliente de la cita por su propio puerto (plan 2026-11-21, corrección 5), calco de IPosCustomerLookup.
        services.AddScoped<ISchedulingCustomerLookup, SchedulingCustomerLookup>();

        // Mismo patrón para `suppliers`: el puerto es suyo y el composition root lo cablea contra
        // los repositorios de Geography.
        services.AddScoped<ISupplierGeographyLookup, SupplierGeographyLookup>();

        // Mismo patrón para `billing` (spec cobros-recurrentes §3.3): guarda clientes y encargados como ids sueltos y el
        // composition root cablea sus puertos contra Customers, Tenancy, Identity y Authorization. Con ruta completa porque
        // importar el namespace choca con Messaging (AssigneesDto, entre otros).
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsCustomerLookup, ServiceContractsCustomerLookup>();
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsMemberDirectory, ServiceContractsMemberDirectory>();
        services.AddSingleton<Modules.ServiceContracts.Application.IServiceContractsConsentGate, ServiceContractsConsentGate>();
        services.AddSingleton<Modules.ServiceContracts.Application.IServiceContractsPhoneNormalizer, ServiceContractsPhoneNormalizer>();
        services.AddSingleton<Modules.ServiceContracts.Application.IServiceContractsIdentificationTypes, ServiceContractsIdentificationTypes>();
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsCustomerProvisioning, ServiceContractsCustomerProvisioning>();
        services.AddScoped<ServiceContractsEmailSender>();
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsCustomerEmail>(provider => provider.GetRequiredService<ServiceContractsEmailSender>());
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsStaffEmail>(provider => provider.GetRequiredService<ServiceContractsEmailSender>());
        services.AddScoped<Modules.ServiceContracts.Application.IServiceContractsWhatsAppOutbound, ServiceContractsMetaWhatsAppSender>();
        services.AddScoped<IUserReferenceProbe, ServiceContractsUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, LoansUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, HrUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, PurchasesUserReferenceProbe>();
        services.AddScoped<IUserReferenceProbe, SupportUserReferenceProbe>();

        // Mismo patrón para `loans` (spec de préstamos 2026-10-31): clientes y encargados son ids sueltos y el composition root cablea sus
        // puertos contra Customers, Tenancy y Authorization. Con ruta completa por el mismo choque de nombres.
        services.AddScoped<Modules.Loans.Application.ILoansCustomerLookup, LoansCustomerLookup>();
        services.AddScoped<Modules.Loans.Application.ILoansMemberDirectory, LoansMemberDirectory>();

        // `purchases` (spec 2026-11-17): proveedor, variante y membresías son ids sueltos de otros módulos; Compras sólo declara
        // puertos y el composition root los cablea contra Suppliers, Catalog y Tenancy.
        services.AddScoped<Modules.Purchases.Application.IPurchasesSupplierLookup, PurchasesSupplierLookup>();
        services.AddScoped<Modules.Purchases.Application.IPurchaseOrderEmail, PurchaseOrderEmailSender>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesCatalogLookup, PurchasesCatalogLookup>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesMemberDirectory, PurchasesMemberDirectory>();
        // Spec WMS T3a §5.6.1: Compras sabe si el tenant recibe con el WMS leyendo wms.settings por nombre (sql-entre-modulos).
        services.AddScoped<Modules.Purchases.Application.IReceivingModeReader, PurchasesReceivingModeReader>();
        // Mayorista fase 3: el catálogo del mayorista, su motor de pedidos (por un scope propio por llamada) y el catálogo propio
        // para la confirmación, enrolado en la transacción del inbox de Compras.
        services.AddScoped<Modules.Purchases.Application.IWholesaleCatalog, PurchasesWholesaleCatalog>();
        services.AddScoped<Modules.Purchases.Application.IWholesaleOrderIntake, PurchasesWholesaleOrderIntake>();
        services.AddScoped<IWholesaleIntakeDirectory, WholesaleIntakeDirectory>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesCatalogWriter, PurchasesCatalogWriter>();
        services.AddScoped<Modules.Purchases.Application.IPurchasesProductImages, PurchasesProductImages>();
        // Y la adenda del contrato: el estado de la relación con el mayorista en la lista y el detalle de proveedores.
        services.AddScoped<ISupplierRelationshipLookup, SuppliersWholesaleRelationshipLookup>();
        // Spec 2026-12-08: si el proveedor tiene órdenes de compra, para eliminarlo y para el canDelete de su detalle.
        services.AddScoped<ISupplierPurchaseOrders, SupplierPurchaseOrders>();
        // Spec 2026-12-11: si alguna fila sin llave foránea de otro módulo nombra la compañía, para no borrarla.
        services.AddScoped<Modules.Companies.Application.ICompanyUsage, CompanyUsageChecker>();

        // Wholesale, spec 2026-11-17: Catalog, Companies, Tenancy, Suppliers y Customers entran por puertos del módulo.
        services.AddScoped<Modules.Wholesale.Application.IWholesaleCatalogReader, WholesaleCatalogReader>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleCompanyLookup, WholesaleCompanyLookup>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleCityLookup, WholesaleCityLookup>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleMemberDirectory, WholesaleMemberDirectory>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleTenantDirectory, WholesaleTenantDirectory>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleSupplierLinker, WholesaleSupplierLinker>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleBillingCompanyEmail, WholesaleBillingCompanyEmail>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleDistributorOrders, WholesaleDistributorOrders>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleCustomerProvisioning, WholesaleCustomerProvisioning>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleCompanyProvisioning, WholesaleCompanyProvisioning>();
        // Spec 2026-11-18: el aviso por WhatsApp de la invitación; Customers (teléfono), Integrations y Mensajería por puertos.
        services.AddScoped<Modules.Wholesale.Application.IWholesalePhoneNormalizer, WholesalePhoneNormalizer>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleWhatsAppConnections, WholesaleWhatsAppConnections>();
        services.AddScoped<Modules.Wholesale.Application.IWholesaleInvitationNoticeSender, WholesaleInvitationNoticeSender>();
        // Spec 2026-11-19: el link para «Copiar», el mismo del correo (Notifications:AppBaseUrl, ruling W1).
        services.AddScoped<Modules.Wholesale.Application.IWholesaleInvitationLinks, WholesaleInvitationLinks>();
        // Ruling W17: el paso de Identity de session-with-password, con la contraseña validada antes de crear al usuario.
        services.AddScoped<WholesaleInvitationPasswordSession>();
        // El paso de Identity de session con Google: aprovisiona sólo si la identidad no tiene usuario, y usa ese usuario.
        services.AddScoped<WholesaleInvitationGoogleSession>();

        // `support` (spec 2026-11-14): clientes, responsables y el calendario son de otros módulos y Soporte sólo declara puertos. El
        // calendario es lunes a viernes, con los festivos de Colombia (que viven en Mensajería) si el tenant es de allá [owner 2026-11-15].
        services.AddScoped<Modules.Support.Application.ISupportCustomerLookup, SupportCustomerLookup>();
        services.AddScoped<Modules.Support.Application.ISupportMemberDirectory, SupportMemberDirectory>();
        // Task-notices spec 2026-11-22 §5.4: the WhatsApp connections (Integrations) and the state of the TaskNotice template (Messaging).
        services.AddScoped<Modules.Support.Application.ISupportTaskNoticeChannels, SupportTaskNoticeChannels>();
        // Spec 2026-11-15 §9.3 (plan L30): the company that answers on the public portal is a Companies company, like IPosCompanyLookup.
        services.AddScoped<Modules.Support.Application.ISupportOrganizationDirectory, SupportOrganizationDirectory>();
        // Fase 4a (plan G8): el «quién soy» de IsMe; null fuera de una sesión.
        services.AddScoped<Modules.Support.Application.ISupportViewer, SupportViewer>();
        // App hub (spec 2026-11-15, plan N4 and N24): Support's topics are authorized against the member's current roles.
        services.AddScoped<Modules.Support.Application.ISupportMemberPermissions, SupportMemberPermissions>();
        Modules.Support.Api.SupportRealtimeExtensions.AddSupportRealtimeAuthorizer(services);
        // Spec 2026-11-22 §9.2: the same for Messaging's topic; its authorizer is registered by AddMessagingRealtime (Bootstrapper does not
        // reference Messaging.Api).
        services.AddScoped<Modules.Messaging.Application.IMessagingMemberPermissions, MessagingMemberPermissions>();
        services.AddAppRealtime();
        services.AddScoped<Modules.Support.Application.ISupportBusinessCalendarSource, SupportBusinessCalendarSource>();
        // Spec 2026-11-21 (Agenda), D-10: los festivos de las franjas, por puerto y con el adaptador de Bootstrapper (calco del de Soporte).
        services.AddScoped<ISchedulingHolidayCalendar, SchedulingHolidayCalendar>();
        // Plan 2026-11-21, Tarea 12: el recordatorio de cita sale por Mensajería (puerto IAppointmentReminderSender) y el cliente, su teléfono y su
        // consentimiento llegan por ISchedulingReminderRecipients; la Agenda no referencia ni Mensajería ni Clientes.
        services.AddScoped<IAppointmentReminderSender, SchedulingReminderSender>();
        services.AddScoped<ISchedulingReminderRecipients, SchedulingReminderRecipients>();
        // Spec 2026-11-23 §2: el estado de la plantilla de recordatorio de la conexión guardada, por puerto y con adaptador hacia Mensajería.
        services.AddScoped<ISchedulingReminderTemplateStatus, SchedulingReminderTemplateStatus>();
        // Soporte fase 2: la conversación, sus mensajes, el feed del seguimiento, los eventos del hilo y las respuestas son de Mensajería y
        // Notifications; Soporte sólo declara los puertos.
        services.AddScoped<Modules.Support.Application.ISupportConversationDirectory, SupportConversationDirectory>();
        services.AddScoped<Modules.Support.Application.ISupportThreadFeed, SupportThreadFeed>();
        services.AddScoped<Modules.Support.Application.ISupportSurveyFeed, SupportSurveyFeed>();
        services.AddScoped<Modules.Support.Application.ISupportAutoCloseFeed, SupportAutoCloseFeed>();
        services.AddScoped<Modules.Support.Application.ISupportConversationEvents, SupportConversationEvents>();
        services.AddScoped<Modules.Support.Application.ISupportReplyChannels, SupportReplyChannels>();
        services.AddScoped<Modules.Support.Application.ISupportReplyEmail, SupportReplyEmailSender>();
        // Soporte fase 4b (H5 y H8): el membrete de la respuesta formal (Companies, Tenancy y Storage) y el PDF en el bucket privado,
        // bajo support/ y sin regla de ciclo de vida.
        services.AddScoped<Modules.Support.Application.ISupportLetterhead, SupportLetterhead>();
        services.AddScoped<Modules.Support.Application.ISupportDocumentStorage, SupportDocumentStorage>();
        // Tarea 8: arma el PDF de la respuesta formal (firma, membrete, «siguiente paso», generación y bucket) antes de crear la fila.
        services.AddScoped<Modules.Support.Application.SupportFormalReplies>();
        // Tarea 11 (H16): el correo de la encuesta con el enlace de calificación (Notifications).
        services.AddScoped<Modules.Support.Application.ISupportSurveyEmail, SupportSurveyEmailSender>();
        // Soporte fase 3: el host del formulario público (plan F28 y F29).
        // Los orígenes del grupo público se validan al arrancar, como Cors:AllowedOrigins (plan F4).
        services.AddOptions<SupportPublicFormOptions>()
            .Bind(configuration.GetSection(SupportPublicFormOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SupportPublicFormOptions>, SupportPublicFormOptionsValidator>();
        services.AddSingleton<Modules.Support.Application.ISupportPublicOptions, SupportPublicOptions>();
        // El grupo anónimo: Turnstile de la tienda (F28), países y celular (F19, F20) y la geografía de Colombia (F19).
        services.AddScoped<Modules.Support.Application.ISupportCaptcha, SupportCaptcha>();
        services.AddScoped<SupportPhoneNormalizer>();
        services.AddScoped<Modules.Support.Application.ISupportCountries>(provider => provider.GetRequiredService<SupportPhoneNormalizer>());
        services.AddScoped<Modules.Support.Application.ISupportPhoneNormalizer>(
            provider => provider.GetRequiredService<SupportPhoneNormalizer>());
        services.AddScoped<Modules.Support.Application.ISupportGeography, SupportGeography>();
        services.AddScoped<Modules.Support.Application.SupportPublicResolver>();
        services.AddScoped<Modules.Support.Application.ISupportTenantBranding, SupportTenantBranding>();
        services.AddScoped<Modules.Support.Application.ISupportOpeningEmail, SupportOpeningEmailSender>();
        services.AddScoped<Modules.Support.Application.SupportOpeningSender>();
        services.AddScoped<Modules.Support.Application.SupportOpeningDelivery>();
        // Fase 4b (H19, H20): la verificación de la consulta, extraída para calificar por la consulta, y la encuesta por el enlace.
        services.AddScoped<Modules.Support.Application.SupportPublicAccess>();
        services.AddScoped<Modules.Support.Application.SupportPublicTicketView>();
        services.AddScoped<Modules.Support.Application.SupportPublicSurveys>();
        services.AddScoped<Modules.Support.Application.SupportSurveyAnswering>();
        // Los adjuntos del formulario (plan F30 a F37): el archivo va por la subida sin miembro de Storage.
        services.AddScoped<Modules.Support.Application.ISupportAttachmentStorage, SupportAttachmentStorage>();

        // `store` (spec de la tienda en línea, 2026-11-03): clientes, catálogo, archivos, empresas y cotizaciones son de otros módulos y
        // Store sólo declara puertos; el composition root los cablea. Los manejadores, a mano y con ruta completa, como Loans: uno
        // olvidado compila, mapea su endpoint y responde 500.
        services.AddScoped<Modules.Store.Application.IStoreTenantLookup, StoreTenantLookup>();
        services.AddScoped<Modules.Store.Application.IStoreFileLookup, StoreFileLookup>();
        services.AddScoped<Modules.Store.Application.IStoreCatalogReader, StoreCatalogReader>();
        services.AddScoped<Modules.Store.Application.IStoreBillingAccounts, StoreBillingAccounts>();
        services.AddScoped<Modules.Store.Application.IStoreCountries, StorePhoneNormalizer>();
        services.AddScoped<Modules.Store.Application.IStorePhoneNormalizer, StorePhoneNormalizer>();
        services.AddScoped<Modules.Store.Application.StoreSettingsComposer>();
        services.AddScoped<Modules.Store.Application.IStoreOrders, StoreOrdersAdapter>();
        services.AddScoped<Modules.Store.Application.IStoreCustomerDirectory, StoreCustomerDirectory>();
        services.AddScoped<Modules.Store.Application.IStoreMemberDirectory, StoreMemberDirectory>();
        services.AddScoped<Modules.Store.Application.IStoreGeography, StoreGeography>();
        services.AddScoped<Modules.Store.Application.StorefrontResolver>();
        services.AddScoped<Modules.Store.Application.PublicCartPricing>();

        // `buyers` (spec 2026-11-07): cuenta de comprador de plataforma. Buyers no referencia Store: el host de la ruta y Turnstile
        // entran por puertos que el composition root cablea. Los manejadores, a mano y con ruta completa: uno olvidado compila,
        // mapea su endpoint y responde 500. El validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<Modules.Buyers.Application.IBuyerStorefronts, BuyerStorefronts>();
        services.AddScoped<Modules.Buyers.Application.IBuyerOrders, BuyerOrdersAdapter>();
        services.AddScoped<Modules.Buyers.Application.IBuyerOrderLinker, BuyerOrderLinker>();
        services.AddScoped<Modules.Buyers.Application.IBuyerCaptcha, BuyerCaptcha>();
        services.AddScoped<Modules.Buyers.Application.BuyerProfileWriter>();
        services.AddScoped<Modules.Buyers.Application.BuyerEmailTokenIssuer>();
        services.AddScoped<Modules.Buyers.Application.BuyerSignup>();
        services.AddBuyersModule();
        services.AddScoped<Modules.Buyers.Application.BuyerSessions>();
        // Store → Buyers (D7): el pedido hashea la contraseña del alta y actualiza el perfil guardado sin ver Buyers.
        services.AddScoped<Modules.Buyers.Application.ReplaceBuyerProfileFromOrder>();
        services.AddScoped<Modules.Store.Application.IStoreBuyerAccounts, StoreBuyerAccounts>();

        // Wms (spec WMS 2026-10-31 §1.3): variantes y ciudades entran por puertos propios; Wms no referencia Catalog ni Geography.
        services.AddScoped<Modules.Wms.Application.IWmsCatalogReader, WmsCatalogReader>();
        services.AddScoped<Modules.Wms.Application.IWmsPurchaseOrderReader, WmsPurchaseOrderReader>();
        // Pedidos de salida (spec T5 §5): Quotations visto desde el WMS, sólo lectura.
        services.AddScoped<Modules.Wms.Application.IWmsOrderReader, WmsOrderReader>();
        // Spec 2026-12-07 (reubicación asistida por IA): la IA del módulo Ai vista desde el WMS, sin referencia entre los dos módulos.
        services.AddScoped<Modules.Wms.Application.IWarehouseAiAnalyst, WmsAiAnalyst>();
        services.AddScoped<Modules.Wms.Application.ReceivingGate>();
        services.AddScoped<Modules.Wms.Application.IWmsGeographyReader, WmsGeographyReader>();
        // Tareas de bodega (spec 2026-11-26): nombres y permisos de las membresías.
        services.AddScoped<Modules.Wms.Application.IWmsMemberDirectory, WmsMemberDirectory>();
        // Spec WMS 2026-11-30 §5.2.4 (R3, D-11): si al operario se le llega ahora (hub o dispositivo push con fcm).
        services.AddScoped<Modules.Wms.Application.IWmsOperatorReachability, WmsOperatorReachability>();
        // Evidencia de novedades (spec 2026-11-26 §8.4, DA-49): archivos WmsEvidence del tenant, en cualquier estado.
        services.AddScoped<Modules.Wms.Application.IWmsEvidenceLookup, WmsEvidenceLookup>();

        // Etiquetas de ubicación (RF-004, P-9): el servicio y la clave son los de Quotations:Pdf, que Wms no ve. Singleton con timeout propio,
        // como AddPdfRenderer: el default de HttpClient son 100 s y qcode-pdf corta la compilación a los 15. La fábrica va tipada con
        // el concreto para que MultiReplicaInventoryTests lo vea y lo escanee (spec 2026-10-29, D-6).
        services.AddSingleton<Modules.Wms.Application.IWmsPdfGateway, WmsPdfGateway>(sp =>
            new WmsPdfGateway(
                new HttpClient { Timeout = TimeSpan.FromSeconds(30) },
                sp.GetRequiredService<IOptions<QuotationsOptions>>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<WmsPdfGateway>>()));

        // Mismo patron (CAT-05) entre `quotations` y `customers`/`catalog`: ninguno referencia al
        // otro directo — QuotationsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules
        // lo impide a proposito — y el composition root cablea los puertos que declara
        // `quotations` contra los repositorios que ya registraron AddCustomersInfrastructure y
        // AddCatalogInfrastructure.
        services.AddScoped<IQuotationCustomerLookup, QuotationCustomerLookup>();
        services.AddScoped<IQuotationAdvisorLookup, QuotationAdvisorLookup>();
        services.AddScoped<IQuotationProductLookup, QuotationProductLookup>();
        services.AddScoped<IQuotationCompanyLookup, QuotationCompanyLookup>();
        // Spec 2026-11-17 §5.3: las tasas de IVA por defecto de Colombia que pide Companies, sobre Catalog y Quotations.
        services.AddScoped<ICompanyDefaultTaxRates, CompanyDefaultTaxRates>();
        // Mismo patron (CAT-05) entre `quotations` y `geography`: resuelve la ciudad de una parte
        // con datos propios para el Excel de pedidos.
        services.AddScoped<IQuotationGeographyLookup, QuotationGeographyLookup>();
        // Spec 2026-11-15 §4: el correo de la cuenta de comprador del pedido, sobre el repositorio de Buyers.
        services.AddScoped<IQuotationBuyerAccountLookup, QuotationBuyerAccountLookup>();
        // Spec 2026-12-05 §3.4: el nombre de la tienda de Shopify de la fila de pedidos, sobre las conexiones de Integrations.
        // AddQuotationsInfrastructure ya corrió y dejó con TryAdd el respaldo que no resuelve nada: este registro va después y gana.
        services.AddScoped<IOrderStoreNameLookup, OrderStoreNameLookup>();
        // Plan 2026-10-21: la cotización y el pedido salen por la conexión de Zenvia del tenant, que vive en Integrations.
        services.AddScoped<IWhatsAppChannelDirectory, QuotationsWhatsAppChannelDirectory>();
        // Spec 2026-10-21 D16/D17: la cotización por la conexión de Meta cruza a Mensajería; scoped por su DbContext.
        services.AddScoped<IMetaWhatsAppSender, QuotationsMetaWhatsAppSender>();
        // Arma la respuesta de una cotizacion con todo lo que su pantalla muestra, para que el
        // navegador no tenga que pedir cliente, miembros y catalogo por separado.
        services.AddScoped<IQuotationResponseComposer, QuotationResponseComposer>();
        services.AddScoped<IOrderResponseComposer, OrderResponseComposer>();
        services.AddScoped<IQuotationProductPricingLookup, QuotationProductPricingLookup>();
        // La tasa del IVA del envío (spec 2026-10-17 §4.2), sobre el repositorio de tasas de Catalog.
        services.AddScoped<IQuotationTaxRateLookup, QuotationTaxRateLookup>();
        // Impuestos por tipo (spec 2026-11-10 §7.5): las retenciones que congela un documento, con las tasas y la UVT de
        // Catalog y las tasas asignadas al cliente de Customers.
        services.AddScoped<IQuotationWithholdingLookup, QuotationWithholdingLookup>();
        // Impuestos por tipo (spec 2026-11-10 §7.2): Catalog verifica el país de una tasa contra las empresas del tenant.
        services.AddScoped<ITaxRateCountrySource, TaxRateCountrySource>();
        // Impuestos por tipo (spec 2026-11-10 §7.4): Customers valida y pinta las retenciones de un cliente contra el
        // catálogo, y Catalog sabe si una tasa está asignada a algún cliente. Dos puertos, un adaptador por lado.
        services.AddScoped<ICustomerTaxRateLookup, CustomerTaxRateLookup>();
        services.AddScoped<ITaxRateCustomerUsage, TaxRateCustomerUsage>();
        // ReteICA por empresa (spec 2026-11-12 §7.2): Catalog valida y pinta el municipio de una tasa municipal.
        services.AddScoped<ITaxRateGeographyLookup, TaxRateGeographyLookup>();
        // ReteICA por empresa (spec 2026-11-12 §7.3): Companies valida y pinta las tasas municipales de una empresa contra el
        // catálogo, y Catalog sabe si una tasa está asignada a alguna empresa. Dos puertos, un adaptador por lado.
        services.AddScoped<ICompanyTaxRateLookup, CompanyTaxRateLookup>();
        services.AddScoped<ITaxRateCompanyUsage, TaxRateCompanyUsage>();
        // Lo que el dominio no puede saber del envío (transportadora activa, recaudo, tasa del tenant):
        // lo usan crear, guardar y previsualizar la cotización y el pedido.
        services.AddScoped<ShippingResolver>();
        services.AddScoped<IQuotationFileLookup, QuotationFileLookup>();
        // Los comprobantes de pago públicos (spec 2026-09-15, P3): el publicador que copia al bucket
        // público o el que no hace nada, según Quotations:PaymentProofs:PublicLinks. Se decide al
        // resolver, con las opciones ya validadas por ValidateOnStart, mismo criterio que
        // IFileScanner en AddStorageInfrastructure. Scoped porque IFileResourceRepository lo es.
        services.AddScoped<PublicPaymentProofPublisher>();
        services.AddScoped<IPaymentProofPublisher>(provider =>
            provider.GetRequiredService<IOptions<QuotationsOptions>>().Value.PaymentProofs.PublicLinks
                ? provider.GetRequiredService<PublicPaymentProofPublisher>()
                : new DisabledPaymentProofPublisher());
        // P2 (spec 2026-09-15): con Quotations:PaymentProofs:PublicLinks encendida, el bucket
        // público es obligatorio. Vive acá porque es el único lugar que ve QuotationsOptions y
        // StorageOptions a la vez. Se suma al QuotationsOptionsValidator de
        // AddQuotationsInfrastructure, que ya declara ValidateOnStart: AddSingleton y no TryAdd,
        // porque con TryAdd este segundo validador no se registraría.
        services.AddSingleton<IValidateOptions<QuotationsOptions>, PaymentProofsOptionsValidator>();

        // El tick del worker de exportaciones. Scoped: ExportJobWorker abre un scope por job para
        // que cada uno tenga su DbContext limpio. Los procesadores por kind se registran con él
        // cuando existen (cotizaciones y pedidos).
        services.AddScoped<ExportJobRunner>();
        services.AddScoped<IExportJobProcessor, QuotationsExportProcessor>();
        // El Excel de pedidos sin indicativo (spec 2026-11-25): el partidor es de Customers.
        services.AddScoped<IQuotationPhoneNumbers, QuotationPhoneNumbers>();
        services.AddScoped<IExportJobProcessor, OrdersExportProcessor>();

        // Reporting es el caso extremo del mismo patron (CAT-05): el modulo no tiene tablas
        // propias, asi que **todos** sus origenes de datos cruzan una frontera de modulo. Van
        // despues de AddQuotationsInfrastructure, AddCustomersInfrastructure,
        // AddCatalogInfrastructure, AddIdentityInfrastructure y AddTenancyInfrastructure, porque
        // los adaptadores dependen de los DbContext que esos registran — y despues del
        // ICustomerGeographyLookup de arriba, que el de clientes reusa.
        services.AddScoped<ReportingPeopleLookup>();
        services.AddScoped<ReportingClientLookup>();
        services.AddScoped<IOrdersReportSource, OrdersReportSource>();
        services.AddScoped<IQuotationsReportSource, QuotationsReportSource>();
        services.AddScoped<IPriceChangeReportSource, PriceChangeReportSource>();
        services.AddScoped<ICustomerReportSource, CustomerReportSource>();
        services.AddScoped<IMarginReportSource, MarginReportSource>();

        // La semilla de arranque del ambiente desplegado (ver SeedOptions): apagada por
        // defecto, y ValidateOnStart la revisa antes de aceptar tráfico, mismo criterio que el
        // resto de las opciones que fallan rápido al arrancar.
        services.AddOptions<SeedOptions>()
            .Bind(configuration.GetSection(SeedOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SeedOptions>, SeedOptionsValidator>();

        // La carga sintética de la exportación (spec 2026-09-13): no hace nada con
        // Seed:ExportLoad:Quotations en 0, que es el default.
        services.AddHostedService<ExportLoadSeedWorker>();

        services.AddAuthorizationCapability(configuration);
        // La identidad del build (spec 2026-10-14): llega por configuración, no compilada, y no es
        // obligatoria. Se construye acá y no por el patrón de options porque OpenTelemetry necesita
        // el valor al registrarse, no al resolverse — y porque con Get<T> una sección ausente es
        // simplemente un objeto vacío, que es exactamente lo que corre en local.
        var deployment = new DeploymentInfo(
            configuration.GetSection(DeploymentOptions.SectionName).Get<DeploymentOptions>()
                ?? new DeploymentOptions(),
            environment);
        services.AddSingleton(deployment);
        services.AddQepObservability(configuration, environment, deployment.BuildNumber);
        var defaultAuthenticationScheme = services.AddQepAuthentication(configuration, environment);
        services.AddQepAuthorization(defaultAuthenticationScheme);
        // Último a propósito (spec 2026-11-13, D-7): agrega el interceptor de timbres a cada DbContext ya registrado.
        Valkey.QueueDoorbellRegistration.AddQueueDoorbellInterceptor(services);
        return services;
    }
}
