using Bootstrapper.Authentication;
using Bootstrapper.Registration;
using Bootstrapper.Valkey;
using Bootstrapper.Valkey.LegalParameters;
using BuildingBlocks.Observability;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Ai.Infrastructure;
using Modules.ApiAccess.Infrastructure;
using Modules.Audit.Infrastructure;
using Modules.Automations.Infrastructure;
using Modules.Buyers.Infrastructure;
using Modules.Catalog.Infrastructure;
using Modules.Companies.Infrastructure;
using Modules.Coordinadora.Infrastructure;
using Modules.Customers.Infrastructure;
using Modules.Geography.Infrastructure;
using Modules.Hr.Infrastructure;
using Modules.Identity.Infrastructure;
using Modules.Integrations.Infrastructure;
using Modules.Loans.Infrastructure;
using Modules.Messaging.Infrastructure;
using Modules.Notifications.Infrastructure;
using Modules.Payroll.Infrastructure;
using Modules.Pipeline.Infrastructure;
using Modules.Platform.Infrastructure;
using Modules.Pos.Infrastructure;
using Modules.Projects.Infrastructure;
using Modules.Purchases.Infrastructure;
using Modules.Quotations.Infrastructure;
using Modules.Reporting.Infrastructure;
using Modules.Scheduling.Infrastructure;
using Modules.ServiceContracts.Infrastructure;
using Modules.Shopify.Infrastructure;
using Modules.Invoicing.Infrastructure;
using Modules.Siigo.Infrastructure;
using Modules.Storage.Infrastructure;
using Modules.Store.Infrastructure;
using Modules.Suppliers.Infrastructure;
using Modules.Support.Infrastructure;
using Modules.Tenancy.Infrastructure;
using Modules.Wholesale.Infrastructure;
using Modules.Wms.Infrastructure;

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
        services.AddProjectsModule();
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
        services.AddProjectsInfrastructure(configuration);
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
        services.AddAutomationsModuleConnectionSlots();

        // Ai (spec 2026-10-29 D-A1, plan 2026-11-12): los agentes IA. Sólo ve Tenancy; conversaciones, conexiones y datos de negocio
        // entran por adaptadores en Bootstrapper. A mano, como el resto: sin registro, 500 (CompositionRootTests).
        services.AddAiInfrastructure(configuration);
        services.AddAiModule();
        services.AddAiModuleAdapters();
        services.AddIntegrationsModuleAdapters();

        // Shopify (spec 2026-10-15): el espejo de pedidos de las tiendas. Sólo ve Tenancy (y Audit para su auditoría atómica);
        // conexiones, clientes, productos, ciudades y pedidos entran por adaptadores que se registran más abajo.
        services.AddShopifyInfrastructure(configuration);

        // Siigo (spec 2026-11-18): la factura electrónica de un pedido en Siigo. Sólo ve Tenancy (y Audit para su auditoría
        // atómica); conexión, pedido, cliente, producto, ciudad y empresa entran por adaptadores que llegan con cada caso de uso.
        services.AddSiigoInfrastructure(configuration);
        services.AddSiigoModule();
        services.AddSiigoModuleAdapters();

        // Facturación electrónica (spec 2026-12-15): con qué proveedor y con qué conexión factura cada empresa. Sólo ve Tenancy y Audit;
        // las empresas (Companies) y cada proveedor (Siigo) entran por los puertos de InvoicingPorts.cs. Va después de Siigo: su adaptador
        // enrola el SiigoDbContext en la transacción de Invoicing.
        services.AddInvoicingInfrastructure(configuration);
        services.AddInvoicingModule();
        services.AddInvoicingModuleAdapters();

        // Coordinadora (spec 2026-11-21): la guía de un pedido. Sólo ve Tenancy (y Audit para su auditoría propia); la conexión
        // (Integrations), el pedido (Quotations) y la ciudad (Geography) entran por los puertos de CoordinadoraPorts.cs, cuyos adaptadores
        // viven en CoordinadoraAdapters.cs (CoordinadoraLayerTests). Sin hosted services ni singletons con estado.
        services.AddCoordinadoraInfrastructure(configuration);
        services.AddCoordinadoraModuleAdapters();
        services.AddCoordinadoraModule();

        // D. Adaptadores de Bootstrapper. Van después de toda la infraestructura: los TryAdd por defecto de un módulo (la reacción a los cambios de
        // pedido de Shopify, el respaldo de IOrderStoreNameLookup de Quotations) tienen que estar puestos antes del adaptador que los reemplaza, y los
        // workers de Shopify arrancan después de los de Siigo y Coordinadora.
        services.AddShopifyModuleAdapters();
        services.AddShopifyModule();
        services.AddQuotationsModuleAdapters();
        services.AddGeographyModuleAdapters();
        services.AddCatalogModuleAdapters();
        services.AddCustomersModuleAdapters();
        services.AddPosModuleAdapters();
        services.AddHrModuleAdapters();
        services.AddPayrollModuleAdapters();
        services.AddMessagingModuleAdapters();
        services.AddNotificationsModuleAdapters();
        services.AddNotificationsModule();
        services.AddAutomationsModuleAdapters();
        services.AddPipelineModuleAdapters();

        // El muestreador de colas y el escritor del registro de llamadas externas (sus IHostedService) arrancan después de los de todos los módulos.
        services.AddPlatformCoreQueueMetrics();
        services.AddSuppliersModuleAdapters();
        services.AddWmsModuleAdapters();
        services.AddTenancyModuleAdapters();
        services.AddStorageModuleAdapters();
        services.AddCompaniesModuleAdapters();
        services.AddSchedulingModuleAdapters();
        services.AddServiceContractsModuleAdapters();

        // IUserReferenceProbe es una colección: la consulta de referencias de usuario recorre los sondeos en este orden.
        services.AddPlatformCoreUserReferenceProbes();
        services.AddLoansModuleAdapters();
        services.AddProjectsModuleAdapters();
        services.AddPurchasesModuleAdapters();
        services.AddWholesaleModuleAdapters();
        services.AddSupportModuleAdapters();
        services.AddPlatformCoreRealtime();
        services.AddSupportModuleRepliesAndPublicFormAdapters(configuration);
        services.AddStoreModuleAdapters();
        services.AddBuyersModuleAdapters();
        services.AddBuyersModule();
        services.AddReportingModuleAdapters();

        // Último de los IHostedService: la carga sintética de la exportación no hace nada con el valor por defecto.
        services.AddPlatformCoreSeeding(configuration);

        services.AddAuthorizationCapability(configuration);
        var deployment = services.AddPlatformDeployment(configuration, environment);
        services.AddQepObservability(configuration, environment, deployment.BuildNumber);
        var defaultAuthenticationScheme = services.AddQepAuthentication(configuration, environment);
        services.AddQepAuthorization(defaultAuthenticationScheme);
        // Último a propósito (spec 2026-11-13, D-7): agrega el interceptor de timbres a cada DbContext ya registrado.
        Valkey.QueueDoorbellRegistration.AddQueueDoorbellInterceptor(services);
        return services;
    }
}
