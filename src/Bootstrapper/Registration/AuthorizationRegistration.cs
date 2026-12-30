using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Ai.Application;
using Modules.ApiAccess.Application;
using Modules.Authorization.Application;
using Modules.Authorization.Domain;
using Modules.Authorization.Infrastructure;
using Modules.Automations.Application;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Coordinadora.Application;
using Modules.Customers.Application;
using Modules.Geography.Application;
using Modules.Hr.Application;
using Modules.Integrations.Application;
using Modules.Invoicing.Application;
using Modules.Messaging.Application;
using Modules.Payroll.Application;
using Modules.Pipeline.Application;
using Modules.Platform.Application;
using Modules.Pos.Application;
using Modules.Pos.Application.Restaurant;
using Modules.Purchases.Application;
using Modules.Quotations.Application;
using Modules.Reporting.Application;
using Modules.Scheduling.Application;
using Modules.Storage.Application;
using Modules.Suppliers.Application;
using Modules.Tenancy.Application;
using Modules.Wholesale.Application;
using LoansPermissions = Modules.Loans.Application.LoansPermissions;
using ProjectsPermissions = Modules.Projects.Application.ProjectsPermissions;
using WmsPermissions = Modules.Wms.Application.WmsPermissions;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using ServiceContractsPermissions = Modules.ServiceContracts.Application.ServiceContractsPermissions;
using StorePermissions = Modules.Store.Application.StorePermissions;
using SupportPermissions = Modules.Support.Application.SupportPermissions;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro de la capacidad Authorization en el composition root: el rol `admin`, las plantillas de rol, el orden de las `PermissionDefinition` de cada módulo, la política de respaldo, el orden de las políticas de cada módulo y los helpers de requisito. Los permisos y las políticas de cada módulo viven en su `<Modulo>Registration`.
/// </summary>
internal static class AuthorizationRegistration
{
    /// <summary>Casos de uso y validadores de Authorization, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddAuthorizationModule(this IServiceCollection services)
    {
        services.AddScoped<
            ICommandHandler<CreateRoleCommand, Modules.Authorization.Domain.Role>,
            CreateRoleHandler>();
        services.AddScoped<
            ICommandHandler<UpdateRoleCommand, Modules.Authorization.Domain.Role>,
            UpdateRoleHandler>();
        services.AddScoped<ICommandHandler<DeleteRoleCommand, bool>, DeleteRoleHandler>();
        services.AddScoped<
            IQueryHandler<ListTenantRolesQuery, IReadOnlyCollection<TenantRoleDefinition>>,
            ListTenantRolesHandler>();
        return services;
    }

    // Registra la capacidad Authorization, el catálogo de sistema (sólo admin) y las plantillas de los roles que se siembran en
    // cada tenant. Las referencias de rol de la membresía (ADR 0016) mapean a la definición de admin o a una fila de
    // authorization.roles del tenant.
    internal static void AddAuthorizationCapability(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // El catalogo del codigo sigue siendo singleton: son constantes del build.
        services.AddSingleton<IRoleCatalog, RoleCatalog>();
        // Spec 2026-10-07: puro y sin estado por tenant, así que singleton como el catálogo del
        // código. Indexa las PermissionDefinition registradas abajo.
        services.AddSingleton<ModuleEntitlementMask>();
        // La vista por tenant NO puede serlo: fusiona los roles que el tenant definio, y esos
        // cambian con un PUT y no con un deploy. Scoped, ademas, es lo que hace que memoizar
        // por request sea correcto — el scope dura lo que el request.
        services.AddScoped<ITenantRoleCatalog, TenantRoleCatalog>();
        services.AddAuthorizationInfrastructure(configuration);
        // Spec 2026-11-25 (roles por tenant): se llaman en el alta del tenant y al arrancar, nunca al resolver permisos. La lista
        // de tenants sale de Tenancy por este adaptador: Authorization no lee sus tablas.
        services.AddScoped<ITenantRoleSeeder, TenantRoleSeeder>();
        services.AddScoped<IStartupSeedTenantSource, TenancyStartupSeedTenantSource>();
        // IAuthorizationService lo registra AddQepValkey (spec 2026-11-13, D-5): AuthorizationService tal cual con
        // Valkey:Areas:Permissions apagado, o decorado por la caché de permisos con el área prendida.
        services.AddScoped<IRolePermissionChecker, RolePermissionChecker>();
        services.AddScoped<IRoleReferenceValidator, RoleReferenceValidator>();
        // Las claves de rol van en inglés y sin prefijo de módulo: a diferencia de un permiso,
        // que es propiedad del módulo que protege el caso de uso (`catalog.product.read`), el
        // rol es transversal al tenant y no pertenece a ninguno. El label que ve la persona es
        // `DisplayName`, en español, y el cliente no traduce la clave: la muestra tal cual la
        // manda el catálogo.
        services.AddSingleton(new RoleDefinition(
            "admin",
            "Administrador",
            "Administra la configuración, membresías y capacidades base del tenant.",
            "Tenancy",
            "high",
            [
                TenancyPermissions.SettingsRead,
                TenancyPermissions.SettingsUpdate,
                TenancyPermissions.AdvisorshipInvite,
                TenancyPermissions.AdvisorshipRead,
                TenancyPermissions.AdvisorshipManage,
                TenancyPermissions.AdvisorshipRolesManage,
                StoragePermissions.FileUpload,
                StoragePermissions.FileRead,
                StoragePermissions.FileDelete,
                StoragePermissions.FilePublish,
                CatalogPermissions.ProductRead,
                CatalogPermissions.ProductManage,
                CatalogPermissions.TaxRateRead,
                CatalogPermissions.TaxRateManage,
                CompaniesPermissions.CompanyRead,
                CompaniesPermissions.CompanyManage,
                CustomersPermissions.CustomerRead,
                CustomersPermissions.CustomerManage,
                CustomersPermissions.CustomerImport,
                // Spec 2026-10-24 D-F1: fusionar duplicados es trabajo de quien atiende al cliente y del admin.
                CustomersPermissions.CustomerMerge,
                // Spec 2026-11-10 D-8: borrar es definitivo; sólo admin (el owner del tenant siempre lo es, `Membership.cs:529`).
                CustomersPermissions.CustomerDelete,
                // Spec 2026-10-26 D-9: quien atiende al titular registra su revocación; el admin también.
                CustomersPermissions.DataConsentRevoke,
                CustomersPermissions.ClassificationRead,
                CustomersPermissions.ClassificationManage,
                // Spec 2026-10-11 §4.3: renombrar o borrar etiquetas y borrar notas ajenas. Sólo admin: el
                // asesor crea etiquetas y notas con CustomerManage, pero no cambia lo que ven todos.
                CustomersPermissions.TagManage,
                CustomersPermissions.NoteModerate,
                QuotationsPermissions.QuotationRead,
                QuotationsPermissions.QuotationManage,
                OrdersPermissions.OrderRead,
                OrdersPermissions.OrderManage,
                // Aprobar es de quien revisa, no de quien registra: admin y facturación, nunca el
                // asesor. El rol vive en código, así que no hay migración de datos.
                OrdersPermissions.OrderApprove,
                // Sólo admin (spec 2026-09-16, decisión 5): anular deshace también un pedido ya
                // aprobado. El rol vive en código, así que no hay migración de datos.
                OrdersPermissions.OrderCancel,
                // Facturar y revertir la facturación (spec 2026-10-05, decisión 5): admin y
                // facturación. El rol vive en código, así que no hay migración de datos.
                OrdersPermissions.OrderInvoice,
                // Los cuatro reportes. Admin es el unico rol que ve los de cambios de precio y
                // padron de clientes: el primero expone el historial comercial completo del
                // catalogo, y el segundo el padron entero con datos de identificacion.
                ReportingPermissions.OrdersRead,
                ReportingPermissions.QuotationRead,
                ReportingPermissions.PriceChangeRead,
                ReportingPermissions.CustomerRead,
                // Sólo admin (decisión 2026-09-24): ver en los reportes de pedidos y cotizaciones
                // a todos los asesores. Sin él, el handler acota el reporte al asesor que llama.
                ReportingPermissions.AllAdvisorsRead,
                // Solo admin: el log expone trazas y mensajes crudos de todos los modulos.
                PlatformPermissions.RequestLogRead,
                PlatformPermissions.RequestLogPurge,
                // Punto de venta (spec 2026-10-07): admin tiene los siete, incluidos descontar y
                // anular, que el cajero no tiene.
                PosPermissions.SaleRead,
                PosPermissions.SaleCreate,
                PosPermissions.SaleCustomer,
                PosPermissions.SaleVoid,
                PosPermissions.SaleDiscount,
                PosPermissions.RegisterOperate,
                PosPermissions.RegisterRead,
                // Restaurante (spec 2026-12-30): admin tiene todos; cancelar platos (907) es sólo suyo.
                RestaurantPermissions.TableRead,
                RestaurantPermissions.TableServe,
                RestaurantPermissions.LayoutManage,
                RestaurantPermissions.KitchenOperate,
                RestaurantPermissions.ItemCancel,
                // Spec 2026-10-08 §2: el admin de fábrica es global, así que estos tres le llegan a
                // todo admin; el filtro de operador los deja vivos sólo en el tenant operador. Quien
                // asigna roles en QCode puede volver a alguien operador: aceptado (radio de explosión).
                OperatorPermissions.TenantsRead,
                OperatorPermissions.ModulesManage,
                OperatorPermissions.TenantsManage,
                // Spec 2026-12-08: eliminar empresas, con el mismo criterio.
                OperatorPermissions.TenantsDelete,
                // Spec 2026-10-26 §6: la consola de ciudades del operador, con el mismo criterio que las tres de arriba.
                GeographyOperatorPermissions.CitiesRead,
                GeographyOperatorPermissions.CitiesManage,
                // Spec 2026-11-10 (Impuestos por tipo): la consola de la unidad tributaria, con el mismo criterio.
                CatalogOperatorPermissions.TaxUnitsRead,
                CatalogOperatorPermissions.TaxUnitsManage,
                // Spec 2026-11-22: la consola de los parámetros legales (nómina), con el mismo criterio.
                HrOperatorPermissions.LegalParametersRead,
                HrOperatorPermissions.LegalParametersManage,
                // Reporte de uso de la plataforma: misma categoría y mismo criterio que los de arriba.
                OperatorPermissions.UsageRead,
                // Colas de la plataforma (spec 2026-11-27): mismo criterio.
                OperatorPermissions.QueuesRead,
                // Spec 2026-10-08 (Integraciones), decisión 3: de fábrica en admin. El rol vive en
                // código, así que no hay migración de datos.
                IntegrationsPermissions.ConnectionRead,
                IntegrationsPermissions.ConnectionManage,
                // Spec 2026-10-09 (Mensajería), decisión 5: la bandeja de WhatsApp. De núcleo; el
                // módulo messaging lo revisa cada handler. El rol vive en código: sin migración.
                MessagingPermissions.ConversationRead,
                MessagingPermissions.ConversationManage,
                // Spec 2026-10-11 §6.4 y decisión 16: las campañas llegan a miles de personas en nombre de la empresa
                // y el costo es por mensaje; de fábrica sólo en admin (no en advisor: P2 del spec).
                MessagingPermissions.CampaignManage,
                // Spec 2026-10-12 D-Q6: lo que el asesor manda en nombre de la empresa lo decide quien administra.
                // El rol vive en código: sin migración.
                MessagingPermissions.QuickReplyManage,
                // Spec 2026-10-15 D-R8: el catálogo de motivos de resolución. El rol vive en código: sin migración.
                MessagingPermissions.ResolutionReasonManage,
                // Spec 2026-10-21 D-H8: el horario decide cuándo atiende el asistente en nombre de la empresa; de fábrica sólo en admin.
                MessagingPermissions.BusinessHoursManage,
                // Spec 2026-12-06 D3: los equipos de la bandeja son configuración del negocio; de fábrica sólo en admin.
                MessagingPermissions.TeamManage,
                // Spec 2026-10-14 D-T5: las plantillas de WhatsApp se gestionan desde QEP; de fábrica sólo en admin.
                MessagingPermissions.TemplateManage,
                // Spec 2026-10-13 D32: el embudo de ventas completo. De núcleo; la capacidad pipeline la revisa cada handler.
                PipelinePermissions.DealRead,
                PipelinePermissions.DealManage,
                PipelinePermissions.SettingsManage,
                // Spec 2026-10-21 D-C10: el chatbot atiende en nombre de la empresa; de fábrica sólo en admin. De núcleo.
                AutomationsPermissions.ChatbotRead,
                AutomationsPermissions.ChatbotManage,
                // Spec 2026-10-29 §1: un agente IA habla con los clientes en nombre de la empresa; de fábrica sólo en admin. De núcleo.
                AiPermissions.AgentRead,
                AiPermissions.AgentManage,
                // Spec 2026-11-17 (copiloto), D-C14 y OC-1: cada pregunta gasta saldo del tenant; de fábrica sólo en admin. De núcleo.
                AiPermissions.CopilotUse,
                AiPermissions.CopilotManage,
                // Spec 2026-10-23 D-14: el directorio de proveedores lo administra quien administra la empresa.
                SuppliersPermissions.Read,
                SuppliersPermissions.Manage,
                // Spec 2026-11-17 (compras): las órdenes de compra las administra quien administra la empresa (P-3, propuesta).
                PurchasesPermissions.OrderRead,
                PurchasesPermissions.OrderManage,
                // Spec 2026-12-03 (compras, confirmar al enviar): los ajustes de Compras, sólo admin; un rol personalizado lo recibe a mano.
                PurchasesPermissions.SettingsManage,
                // Spec 2026-11-17 (mayorista), P-3 aprobada: distribuidores los administra quien administra la empresa. Las listas de
                // precios son catalog.price_list.manage desde el spec 2026-11-22 (más abajo).
                WholesalePermissions.DistributorRead,
                WholesalePermissions.DistributorManage,
                // Spec 2026-12-15 (facturación electrónica): configurar (también Siigo, tarjeta 511), emitir y ver las fallas.
                InvoicingPermissions.SettingsManage,
                InvoicingPermissions.InvoiceIssue,
                InvoicingPermissions.CallsRead,
                // Spec 2026-11-21 (integración Coordinadora) §5.6: configurar la conexión y generar guías.
                CoordinadoraPermissions.SettingsManage,
                CoordinadoraPermissions.ShipmentManage,
                // Spec cobros-recurrentes (owner, 2026-10-29): los servicios que el tenant cobra de forma recurrente los administra quien administra la empresa.
                ServiceContractsPermissions.Read,
                ServiceContractsPermissions.Manage,
                // Spec de préstamos (2026-10-31): los préstamos que la empresa otorga los administra quien administra la empresa.
                LoansPermissions.Read,
                LoansPermissions.Manage,
                // Spec 2026-12-15 (proyectos, rebanada 1): de núcleo; la capacidad projects la revisa cada handler. De fábrica sólo en admin.
                ProjectsPermissions.Read,
                ProjectsPermissions.Manage,
                ProjectsPermissions.Work,
                ProjectsPermissions.BillingManage,
                // Spec 2026-11-20 (RRHH fase 1): empleados y contratos los administra quien administra la empresa; ningún otro rol de
                // sistema los lleva (el salario y los datos bancarios son sensibles).
                HrPermissions.EmployeeRead,
                HrPermissions.EmployeeManage,
                HrPermissions.ContractRead,
                HrPermissions.ContractManage,
                HrPermissions.SettingsManage,
                // Spec 2026-11-23 (exámenes médicos): datos de salud; sólo admin los lleva de fábrica.
                HrPermissions.MedicalRead,
                HrPermissions.MedicalManage,
                // Spec 2026-11-21 (nómina): los cuatro permisos ven plata; sólo admin los lleva de fábrica.
                PayrollPermissions.PeriodRead,
                PayrollPermissions.PeriodManage,
                PayrollPermissions.PeriodApprove,
                PayrollPermissions.SettingsManage,
                // Spec 2026-12-13: también lo lleva la plantilla «Empleado», que debe ser subconjunto de admin.
                PayrollPermissions.RequestOwn,
                // Spec 2026-12-13: cargar saldos de vacaciones de cualquier empleado; sólo admin.
                PayrollPermissions.RequestManage,
                // Spec 2026-11-21 (Agenda): admin lleva los cinco; las dos plantillas de la Agenda llevan los operativos y ninguna
                // la configuración (servicios, reglas y estructura son del administrador).
                SchedulingPermissions.AppointmentRead,
                SchedulingPermissions.AppointmentManage,
                SchedulingPermissions.AvailabilityManage,
                SchedulingPermissions.AgendaReadAll,
                SchedulingPermissions.SettingsManage,
                // Spec 2026-11-14 (soporte, C1): admin atiende tickets y además configura los tipos y el umbral de «por vencer».
                SupportPermissions.Read,
                SupportPermissions.Manage,
                SupportPermissions.SettingsManage,
                // Spec 2026-11-22 (tareas internas) D-4: los cuatro roles de fábrica pueden usar tareas.
                SupportPermissions.TaskUse,
                // Spec de la tienda en línea (owner, 2026-11-03): publicar la tienda y fijar sus cuentas de cobro es de admin y de nadie más.
                // La bandeja de solicitudes ya la tiene: es quotations.order.manage, el permiso de Pedidos.
                StorePermissions.SettingsManage,
                // Spec 2026-10-30: una clave de API actúa en nombre de la empresa sin que nadie esté conectado; de fábrica sólo en admin.
                ApiAccessPermissions.ApiKeyManage,
                // Spec 2026-11-10 §5: el costo y el margen son dato comercial sensible; de fábrica sólo en admin.
                CatalogPermissions.ProductCostRead,
                CatalogPermissions.ProductCostManage,
                // Spec 2026-11-22 (D-10): listas de precios por canal; las administra quien administra el catálogo.
                CatalogPermissions.PriceListManage,
                ReportingPermissions.MarginRead,
                // Spec WMS 2026-10-31 §11.5: de fábrica sólo en admin; el resto de roles los recibe como rol custom del tenant.
                WmsPermissions.WarehouseManage,
                WmsPermissions.OwnerManage,
                WmsPermissions.ProfileManage,
                WmsPermissions.DocumentRead,
                WmsPermissions.StockRead,
                WmsPermissions.StockExport,
                WmsPermissions.AdjustmentPropose,
                WmsPermissions.AdjustmentApprove,
                WmsPermissions.PurchaseOrderManage,
                WmsPermissions.TransferManage,
                WmsPermissions.TransferDispatch,
                WmsPermissions.ReceiptPerform,
                WmsPermissions.ReceiptManage,
                WmsPermissions.PutawayPerform,
                WmsPermissions.DiscrepancyResolve,
                WmsPermissions.CountPerform,
                WmsPermissions.CountApprove,
                WmsPermissions.TaskManage,
                WmsPermissions.InventoryEventsManage,
                WmsPermissions.OutboundManage,
                WmsPermissions.PickPerform,
                WmsPermissions.PackPerform,
                WmsPermissions.ShipmentDispatch,
                WmsPermissions.ProductivityRead,
                // Spec 2026-12-07 (perfil operativo): sólo admin; ninguna plantilla los lleva.
                WmsPermissions.IntelligenceRead,
                WmsPermissions.IntelligenceManage
            ]));
        // Spec 2026-11-25 (roles por tenant): admin es el único rol de sistema. Las de abajo son plantillas: no conceden
        // nada ni salen en ningún catálogo; TenantRoleSeeder crea con ellas las filas de authorization.roles de cada tenant, que
        // el tenant edita o borra. Un permiso nuevo en una plantilla sólo llega a los tenants nuevos.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.Advisor,
            "Asesor",
            "Gestiona clientes y consulta los datos maestros con los que cotiza.",
            [
                TenancyPermissions.SettingsRead,
                TenancyPermissions.AdvisorshipRead,
                CatalogPermissions.ProductRead,
                // Sólo lectura: cambiar una tasa mueve los totales de toda cotización, así que
                // TaxRateManage es high y queda en admin. Ratificado en el gate CAT-00.
                CatalogPermissions.TaxRateRead,
                // Solo lectura, mismo criterio que producto: una asesora cotiza contra las
                // empresas que ya existen; darlas de alta y desactivarlas es de admin.
                CompaniesPermissions.CompanyRead,
                // Lectura y gestion: dar de alta y editar clientes es el trabajo diario de una
                // asesora, a diferencia de empresas y productos, que son datos maestros que
                // configura el admin. Importar queda afuera — mil clientes de una vez no es la
                // misma autoridad, y el gate CLI-00 pide mapearlo por separado.
                CustomersPermissions.CustomerRead,
                CustomersPermissions.CustomerManage,
                // Spec 2026-10-24 D-F1: el asesor es quien ve los duplicados en la bandeja y en el listado.
                CustomersPermissions.CustomerMerge,
                // Spec 2026-10-26 D-9: el asesor es quien recibe el pedido de revocación del titular.
                CustomersPermissions.DataConsentRevoke,
                // Mismo criterio que CustomerRead/CustomerManage y no el de CustomerImport:
                // gestionar clasificaciones es trabajo diario de un asesor, no una operacion
                // privilegiada.
                CustomersPermissions.ClassificationRead,
                CustomersPermissions.ClassificationManage,
                // Lectura y gestion: cotizar (crear, agregar lineas, editar el borrador, enviar,
                // anular) es el trabajo diario de la asesora, a diferencia de producto/empresa,
                // que son catalogos maestros que administra otro rol.
                QuotationsPermissions.QuotationRead,
                QuotationsPermissions.QuotationManage,
                // US-12/US-14: enviar una cotizacion sube su PDF a Storage, y convertir en pedido
                // sube los comprobantes de pago -- las dos acciones de la asesora que tocan
                // archivos.
                StoragePermissions.FileUpload,
                StoragePermissions.FileRead,
                // Convertir una cotizacion aprobada en pedido (US-13 a US-16) es la continuacion
                // natural de cotizar, no una operacion separada que administre otro rol. Aprobar
                // (OrderApprove) queda afuera a proposito: quien registra el pedido no lo revisa.
                OrdersPermissions.OrderRead,
                OrdersPermissions.OrderManage,
                // Spec 2026-11-21 (integración Coordinadora) §5.6: quien prepara el pedido genera su guía. Configurar la conexión es de admin.
                CoordinadoraPermissions.ShipmentManage,
                // Solo los dos reportes de su trabajo diario. Cambios de precio y padron de
                // clientes quedan en admin: son la vista agregada del negocio, no la operacion.
                ReportingPermissions.OrdersRead,
                ReportingPermissions.QuotationRead,
                // Spec 2026-10-09 (Mensajería), decisión 5: la asesora lee y responde la bandeja.
                MessagingPermissions.ConversationRead,
                MessagingPermissions.ConversationManage,
                // Spec 2026-10-15 D-R8: la asesora también corrige y archiva los motivos con que resuelve (decisión del owner).
                MessagingPermissions.ResolutionReasonManage,
                // Spec 2026-10-13 D32: la asesora trabaja sus negocios; los ajustes del embudo los decide quien administra.
                PipelinePermissions.DealRead,
                PipelinePermissions.DealManage,
                // Spec 2026-11-14 (soporte, C1): el asesor atiende los tickets; configurar los tipos y el umbral es de admin.
                SupportPermissions.Read,
                SupportPermissions.Manage,
                SupportPermissions.TaskUse,
                // Spec 2026-11-17 (mayorista), P-3 aprobada: el asesor ve los distribuidores (es el asesor asignado); invitar,
                // editar y bloquear, y las listas de precios, son de admin.
                WholesalePermissions.DistributorRead
            ]));
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.Billing,
            "Facturación",
            "Consulta la información de clientes necesaria para facturar.",
            [
                TenancyPermissions.SettingsRead,
                CustomersPermissions.CustomerRead,
                // Facturación ve clientes y pedidos, y aprueba y factura pedidos (abajo). No ve cotizaciones:
                // QuotationRead queda afuera a propósito (decisión del owner, 2026-10-01); lo que
                // necesita para facturar lo trae el detalle del pedido. Sólo lectura en pedidos,
                // salvo aprobar y facturar: facturar necesita ver el estado del pago y los comprobantes, no
                // convertir ni editar -- eso sigue siendo trabajo de la asesora.
                OrdersPermissions.OrderRead,
                // Dar el visto bueno al pedido: facturación revisa el pago y los comprobantes antes
                // de facturar, y es quien aprueba lo que la asesora registró.
                OrdersPermissions.OrderApprove,
                // Marcar como facturado lo que ya facturó afuera, y revertir la marca si se
                // equivocó (spec 2026-10-05, decisión 5). Es sólo el estado del pedido: la factura
                // no la emite QEP.
                OrdersPermissions.OrderInvoice,
                // Ver los comprobantes desde el detalle del pedido: el pedido sólo guarda el fileId,
                // y el enlace lo emite POST /files/{id}/download-url, que exige este permiso. Sin él,
                // OrderRead muestra la lista de comprobantes pero ninguno se abre (403).
                StoragePermissions.FileRead,
                // Spec 2026-10-23 D-14: facturación paga a los proveedores, así que ve y gestiona el directorio.
                SuppliersPermissions.Read,
                SuppliersPermissions.Manage,
                // Facturación cobra los servicios recurrentes: ve «Por cobrar» y marca los pagos (owner, 2026-10-29).
                ServiceContractsPermissions.Read,
                ServiceContractsPermissions.Manage,
                // Facturación cobra las cuotas de los préstamos: las ve y las marca pagadas (spec de préstamos, 2026-10-31).
                LoansPermissions.Read,
                LoansPermissions.Manage,
                // Decisión del owner (2026-11-24): facturación ve las empresas y configura la conexión de Siigo (con
                // invoicing.settings.manage, más abajo). De Integraciones sólo lee: integrations.connection.manage daría también WhatsApp,
                // Instagram y Shopify, así que crear, editar la credencial y desconectar siguen siendo de admin.
                CompaniesPermissions.CompanyRead,
                IntegrationsPermissions.ConnectionRead,
                // Decisión del owner (2026-11-25): facturación ve las fallas de las llamadas al proveedor para saber por qué no salió
                // su factura, aunque la petición y la respuesta lleven datos del cliente. Spec 2026-12-15: emite con
                // invoicing.invoice.issue, como marca el pedido facturado (quotations.order.invoice).
                InvoicingPermissions.SettingsManage,
                InvoicingPermissions.InvoiceIssue,
                InvoicingPermissions.CallsRead,
                // Spec 2026-11-22 (tareas internas) D-4: cualquier miembro crea y trabaja tareas; no ve tickets de clientes.
                SupportPermissions.TaskUse
            ]));
        // Spec 2026-10-07, decisión 4: vende, abre y cierra su caja y lee sus ventas. Sin
        // descuentos ni anulación, y sin catálogo ni clientes: /pos/products le da lo que la caja
        // dibuja y elige o crea el cliente de la venta por /pos/customers, sin el padrón de Clientes
        // (spec 2026-10-14, decisión 4). Un tenant que quiera cajeros con descuento edita este
        // rol o hace uno propio.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.Cashier,
            "Cajero",
            "Vende en el punto de venta y abre y cierra su propia caja.",
            [
                PosPermissions.SaleRead,
                PosPermissions.SaleCreate,
                PosPermissions.SaleCustomer,
                PosPermissions.RegisterOperate,
                // Spec 2026-12-30 (restaurante): el cajero ve el salón, no atiende mesas. Sólo llega a tenants nuevos.
                RestaurantPermissions.TableRead,
                // Spec 2026-11-22 (tareas internas) D-4: cualquier miembro crea y trabaja tareas; no ve tickets de clientes.
                SupportPermissions.TaskUse
            ]));
        // Spec 2026-11-21 (Agenda): su D-13 (roles de sistema en código) la reemplaza el spec 2026-11-25; se siembran como los
        // demás, en todo tenant y no al activar el módulo, y con el módulo apagado no son asignables (RoleAssignability). Llevan
        // sólo permisos de la Agenda, a propósito: uno de núcleo (Clientes) los haría asignables en un tenant sin Agenda, así que
        // la búsqueda y el alta de clientes de la cita irán por la propia Agenda, como en el POS. Ninguno lleva
        // `settings.manage`: servicios, reglas y estructura son del administrador.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.SchedulingManager,
            "Gestor de agenda",
            "Ve y administra las agendas de todos los médicos o recursos: citas, franjas y bloqueos.",
            [
                SchedulingPermissions.AppointmentRead,
                SchedulingPermissions.AppointmentManage,
                SchedulingPermissions.AvailabilityManage,
                SchedulingPermissions.AgendaReadAll
            ]));
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.SchedulingProvider,
            "Profesional de agenda",
            "Ve y administra su propia agenda: la del recurso vinculado a su usuario.",
            [
                SchedulingPermissions.AppointmentRead,
                SchedulingPermissions.AppointmentManage,
                SchedulingPermissions.AvailabilityManage
            ]));
        // Spec 2026-11-28 (plantillas de rol de bodega, aprobado por el owner): a diferencia de las de arriba, llevan módulo y se
        // siembran al prender `wms` en un tenant (ITenantModulesActivated) y en la reparación del arranque, no en el alta. Sólo
        // permisos del WMS, a propósito: uno de otro módulo haría el rol asignable con el WMS apagado. Ninguno lleva
        // `wms.inventory_event.manage` (descartar un evento deja inventario sin aplicar) ni `*.manage` de maestros.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.WarehouseSupervisor,
            "Supervisor de bodega",
            "Reparte y supervisa el trabajo de la bodega, resuelve novedades y aprueba ajustes y conteos.",
            [
                WmsPermissions.DocumentRead,
                WmsPermissions.StockRead,
                WmsPermissions.TaskManage,
                WmsPermissions.DiscrepancyResolve,
                WmsPermissions.AdjustmentApprove,
                // Hoy inerte (aprobar un conteo es aprobar su ajuste, y eso lo guarda adjustment.approve): queda para que el rol no
                // cambie cuando se use.
                WmsPermissions.CountApprove,
                // Spec T5 D-8 (aprobado por el owner): liberar, asignar y cancelar pedidos de salida y sus reglas. Sólo llega a tenants nuevos.
                WmsPermissions.OutboundManage,
                // Spec 2026-12-02 de productividad del supervisor D-1 (aprobado por el owner). Sólo llega a tenants nuevos: en los que ya tienen el
                // rol lo agrega alguien desde la consola.
                WmsPermissions.ProductivityRead,
                // Spec 2026-12-04 (aprobado por el owner): abrir, iniciar, confirmar y descartar una recepción es del supervisor; el
                // operario sólo cuenta. Sólo llega a tenants nuevos: en los que ya tienen el rol se agrega a mano en la consola de roles.
                WmsPermissions.ReceiptManage
            ],
            ModuleKeys.Wms));
        // Sin `wms.stock.read` a propósito: un Count es a ciegas, y darle las existencias al operario le deja ver lo esperado por
        // otro camino. Tampoco `adjustment.propose`: es de supervisión y administración. `document.read` es obligatorio para toda
        // acción del operario (siguiente tarea, reclamar, confirmar, contar) y para reportar una novedad.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.WarehouseOperator,
            "Operario de bodega",
            "Ejecuta las tareas que le asignan o le llegan por Siguiente tarea: ubicar mercancía y contar, y cuenta lo que llega al muelle.",
            [
                WmsPermissions.DocumentRead,
                // D-7 (spec T4 §5.8, autorizado por el owner): sin `wms.receipt.perform` sólo `admin` contaba y confirmaba una
                // recepción, y es el operario quien cuenta en el muelle. Las plantillas nunca pisan un rol existente: a los tenants
                // que ya prendieron `wms` se les agrega a mano en la consola de roles.
                WmsPermissions.ReceiptPerform,
                WmsPermissions.PutawayPerform,
                WmsPermissions.CountPerform,
                // T6 D-10 (aprobado por el owner, 2026-11-29): el operario recoge los pedidos de salida. Sólo llega a tenants nuevos:
                // a los que ya prendieron `wms` se les agrega a mano en la consola de roles, como `wms.receipt.perform` en T4.
                WmsPermissions.PickPerform,
                // T7 D-10 (aprobado por el owner, 2026-12-02): y los empaca y despacha. Sólo llega a tenants nuevos, como el de picking.
                WmsPermissions.PackPerform,
                WmsPermissions.ShipmentDispatch
            ],
            ModuleKeys.Wms));
        // Se siembra al prender `hr` (contrato del owner, 2026-12-13). Su único permiso es de nómina, así que sin `payroll` el rol
        // existe pero no es asignable (`RoleAssignability`).
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.Employee,
            "Empleado",
            "Pide vacaciones e incapacidades y consulta las suyas.",
            [PayrollPermissions.RequestOwn],
            ModuleKeys.Hr));
        // Spec 2026-12-30 (restaurante): se siembran al prender `restaurant`. Sólo permisos del restaurante, a propósito: no llevan
        // SupportPermissions.TaskUse (D-16) porque un permiso de otro módulo haría el rol asignable con `restaurant` apagada.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.Waiter,
            "Mesero",
            "Atiende las mesas del salón. No cobra.",
            [
                RestaurantPermissions.TableRead,
                RestaurantPermissions.TableServe
            ],
            ModuleKeys.Restaurant));
        // El permiso de cocina todavía no lo usa ninguna ruta (D-15): la plantilla se siembra una sola vez, y un rol vacío quedaría
        // vacío en los tenants ya creados.
        services.AddSingleton(new RoleTemplate(
            RoleTemplateKeys.Kitchen,
            "Cocina",
            "Prepara las comandas del restaurante.",
            [RestaurantPermissions.KitchenOperate],
            ModuleKeys.Restaurant));
        services.AddTenancyModulePermissions();
        services.AddStorageModulePermissions();
        services.AddCatalogModulePermissions();
        services.AddCompaniesModulePermissions();
        services.AddCustomersModulePermissions();
        services.AddQuotationsModulePermissions();
        services.AddReportingModulePermissions();
        services.AddPlatformModulePermissions();
        services.AddPosModulePermissions();
        services.AddTenancyModuleOperatorPermissions();
        services.AddGeographyModuleOperatorPermissions();
        services.AddCatalogModuleOperatorPermissions();
        services.AddHrModuleOperatorPermissions();
        services.AddTenancyModuleOperatorUsagePermissions();
        services.AddIntegrationsModulePermissions();
        services.AddMessagingModulePermissions();
        services.AddPipelineModulePermissions();
        services.AddAutomationsModulePermissions();
        services.AddAiModulePermissions();
        services.AddSuppliersModulePermissions();
        services.AddPurchasesModulePermissions();
        services.AddWholesaleModulePermissions();
        services.AddInvoicingModulePermissions();
        services.AddCoordinadoraModulePermissions();
        services.AddApiAccessModulePermissions();
        services.AddServiceContractsModulePermissions();
        services.AddLoansModulePermissions();
        services.AddProjectsModulePermissions();
        services.AddHrModulePermissions();
        services.AddPayrollModulePermissions();
        services.AddSchedulingModulePermissions();
        services.AddSupportModulePermissions();
        services.AddStoreModulePermissions();
        services.AddWmsModulePermissions();
    }

    // Las políticas de autorización: la de respaldo y, de cada módulo, las suyas (`Add<Modulo>ModulePolicies`).
    internal static void AddQepAuthorization(this IServiceCollection services, string defaultAuthenticationScheme)
    {
        services.AddAuthorizationBuilder()
            // Un endpoint sin metadatos de autorización exige al menos un usuario autenticado en vez de quedar abierto (los
            // anónimos llevan AllowAnonymous a propósito; EndpointAuthorizationTests los enumera). No reemplaza el permiso por
            // ruta ni la revalidación del handler: sólo cierra el olvido. También aplica a un request que no casa con ningún
            // endpoint, así que una ruta inexistente o un método no permitido responden 401 al anónimo, no 404 ni 405: es
            // consecuencia buscada, y no revela qué rutas existen. Acepta los dos esquemas que autentican algo (el por defecto de
            // esta rama, cookie de sesión o stub, y la clave de API): el cliente externo con clave válida que pide una ruta
            // /api/v1/external inexistente o con método no permitido recibe 404/405 y no 401. La clave sigue sin ser el esquema por
            // defecto, así que no entra a las rutas internas, que piden el suyo.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(defaultAuthenticationScheme, ApiKeyDefaults.AuthenticationScheme)
                .RequireAuthenticatedUser()
                .Build())
            .AddTenancyModulePolicies()
            .AddStorageModulePolicies()
            .AddCatalogModulePolicies()
            .AddCompaniesModulePolicies()
            .AddCustomersModulePolicies()
            .AddQuotationsModulePolicies()
            .AddReportingModulePolicies()
            .AddPlatformModulePolicies()
            .AddPosModulePolicies()
            .AddGeographyModulePolicies()
            .AddHrModulePolicies()
            .AddIntegrationsModulePolicies()
            .AddMessagingModulePolicies()
            .AddPipelineModulePolicies()
            .AddAutomationsModulePolicies()
            .AddAiModulePolicies()
            .AddSuppliersModulePolicies()
            .AddPurchasesModulePolicies()
            .AddWholesaleModulePolicies()
            .AddInvoicingModulePolicies()
            .AddCoordinadoraModulePolicies()
            .AddServiceContractsModulePolicies()
            .AddLoansModulePolicies()
            .AddProjectsModulePolicies()
            .AddPayrollModulePolicies()
            .AddSchedulingModulePolicies()
            .AddSupportModulePolicies()
            .AddStoreModulePolicies()
            .AddApiAccessModulePolicies()
            .AddWmsModulePolicies();
    }

    internal static void AddPermissionRequirement(
        AuthorizationPolicyBuilder policy,
        string permission)
    {
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(QepClaimTypes.Permission, permission);
    }

    internal static void AddAnyPermissionRequirement(
        AuthorizationPolicyBuilder policy,
        params string[] permissions)
    {
        policy.RequireAuthenticatedUser();
        policy.RequireClaim(QepClaimTypes.Permission, permissions);
    }
}
