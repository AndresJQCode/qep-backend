using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Authorization.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure;
using Modules.Tenancy.Application;
using ModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Quotations en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class QuotationsRegistration
{
    /// <summary>Casos de uso y validadores de Quotations, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddQuotationsModule(this IServiceCollection services)
    {
        // Quotations, fase 1 (borrador: crear, agregar/editar/quitar lineas, editar encabezado).
        // Los seis van aca por la misma razon que el resto: el dispatcher resuelve por registro
        // explicito, y un caso de uso que se olvide compila, mapea su endpoint y falla recien en
        // runtime con 500 al no encontrar handler.
        services.AddScoped<
            ICommandHandler<CreateQuotationCommand, QuotationDto>,
            CreateQuotationHandler>();
        // Lo comparten la creación y su cálculo previo sin id (spec 2026-10-18 §7.3).
        services.AddScoped<QuotationDraftBuilder>();
        services.AddScoped<
            IQueryHandler<GetQuotationQuery, QuotationDto>,
            GetQuotationHandler>();
        services.AddScoped<
            IQueryHandler<ListQuotationsQuery, QuotationPage>,
            ListQuotationsHandler>();
        // Comando y no query desde la exportación asíncrona: encola un job (spec 2026-09-12).
        services.AddScoped<
            ICommandHandler<ExportQuotationsCommand, ExportJobAccepted>,
            ExportQuotationsHandler>();
        services.AddScoped<
            IQueryHandler<ListQuotationHistoryQuery, IReadOnlyList<QuotationHistoryEntryDto>>,
            ListQuotationHistoryHandler>();

        services.AddScoped<
            ICommandHandler<ChangeQuotationClientCommand, QuotationDto>,
            ChangeQuotationClientHandler>();
        services.AddScoped<
            ICommandHandler<AddQuotationItemCommand, QuotationDto>,
            AddQuotationItemHandler>();
        services.AddScoped<
            ICommandHandler<UpdateQuotationItemCommand, QuotationDto>,
            UpdateQuotationItemHandler>();
        services.AddScoped<
            ICommandHandler<RemoveQuotationItemCommand, QuotationDto>,
            RemoveQuotationItemHandler>();
        services.AddScoped<
            ICommandHandler<BatchUpdateQuotationItemsCommand, QuotationDto>,
            BatchUpdateQuotationItemsHandler>();
        // El guardado de una vez del editor y su cálculo previo. Los validadores no se registran
        // acá —los levanta el escaneo de ensamblado—, pero los handlers sí: el dispatcher resuelve
        // por registro explícito y uno que falte compila, mapea su endpoint y falla recién en
        // runtime con 500.
        services.AddScoped<
            ICommandHandler<SaveQuotationCommand, QuotationDto>,
            SaveQuotationHandler>();
        services.AddScoped<
            IQueryHandler<PreviewQuotationQuery, QuotationDto>,
            PreviewQuotationHandler>();
        // El cálculo de una cotización nueva sin id (spec 2026-10-18 §7): mismo armado que la creación.
        services.AddScoped<
            IQueryHandler<PreviewNewQuotationQuery, QuotationDto>,
            PreviewNewQuotationHandler>();
        services.AddScoped<
            ICommandHandler<SendQuotationCommand, QuotationDto>,
            SendQuotationHandler>();
        services.AddScoped<
            ICommandHandler<MarkQuotationSentCommand, QuotationDto>,
            MarkQuotationSentHandler>();
        services.AddScoped<
            ICommandHandler<VoidQuotationCommand, QuotationDto>,
            VoidQuotationHandler>();
        // Tarjeta 604: eliminar una cotización en borrador (borrado lógico). Sin esta línea compila y la ruta responde 500.
        services.AddScoped<
            ICommandHandler<DeleteQuotationCommand, bool>,
            DeleteQuotationHandler>();
        // Tarjeta 606: eliminar un pedido sin consecuencias. Sin esta línea y la del puerto, compila y la ruta responde 500.
        services.AddScoped<
            ICommandHandler<DeleteOrderCommand, bool>,
            DeleteOrderHandler>();
        services.AddScoped<IOrderDeletionBlockers, OrderDeletionBlockers>();
        services.AddScoped<
            ICommandHandler<ExportQuotationPdfCommand, QuotationPdfExportDto>,
            ExportQuotationPdfHandler>();
        services.AddScoped<
            IQueryHandler<GetOrderQuery, OrderDetailDto>,
            GetOrderHandler>();
        services.AddScoped<
            IQueryHandler<PreviewQuotationConversionQuery, QuotationConversionPreviewDto>,
            PreviewQuotationConversionHandler>();
        services.AddScoped<
            IQueryHandler<ListOrdersQuery, OrderPage>,
            ListOrdersHandler>();
        services.AddScoped<
            ICommandHandler<ExportOrdersCommand, ExportJobAccepted>,
            ExportOrdersHandler>();
        services.AddScoped<
            IQueryHandler<GetOrderByIdQuery, OrderDetailDto>,
            GetOrderByIdHandler>();
        services.AddScoped<
            ICommandHandler<CancelOrderCommand, OrderDto>,
            CancelOrderHandler>();
        services.AddScoped<
            ICommandHandler<InvoiceOrderCommand, OrderDto>,
            InvoiceOrderHandler>();
        services.AddScoped<
            ICommandHandler<RevertOrderInvoicingCommand, OrderDto>,
            RevertOrderInvoicingHandler>();
        // Las acciones del pedido de spec 2026-11-10: pagado, preparado y archivado, con sus deshacer.
        services.AddScoped<ICommandHandler<MarkOrderPaidCommand, OrderDto>, MarkOrderPaidHandler>();
        services.AddScoped<ICommandHandler<UnmarkOrderPaidCommand, OrderDto>, UnmarkOrderPaidHandler>();
        services.AddScoped<ICommandHandler<PrepareOrderCommand, OrderDto>, PrepareOrderHandler>();
        // Spec WMS T7 §5.6: lo que hace el empaque terminado del WMS (lo usa QuotationsWmsEventsProcessor).
        services.AddScoped<WmsOrderPackedApplier>();
        // Spec 2026-12-15 (CA-3): lo que hace la reasignación de la tarea de estimación en Soporte (lo usa QuotationsSupportEventsProcessor).
        services.AddScoped<ProjectEstimationTaskReassignedApplier>();
        // Spec 901 §3.4: lo que hace un borrador cuando cambian los datos tributarios de su cliente (lo usa
        // QuotationsCustomerEventsProcessor).
        services.AddScoped<CustomerTaxDataApplier>();
        // Spec 903 §3.3: lo mismo cuando cambia el catálogo (lo usa DraftCatalogRefreshProcessor).
        services.AddScoped<CatalogPricingApplier>();
        // Mayorista fase 3 (D-1, D-2): aprobar el pedido de un distribuidor.
        services.AddScoped<ICommandHandler<ApproveWholesaleOrderCommand, OrderDto>, ApproveWholesaleOrderHandler>();
        services.AddScoped<ICommandHandler<UndoOrderPreparationCommand, OrderDto>, UndoOrderPreparationHandler>();
        services.AddScoped<ICommandHandler<ArchiveOrderCommand, OrderDto>, ArchiveOrderHandler>();
        services.AddScoped<ICommandHandler<UnarchiveOrderCommand, OrderDto>, UnarchiveOrderHandler>();
        // Spec 2026-11-15 §4: el asesor cambia o quita la cuenta de comprador del pedido de la tienda. El validador entra con
        // AddValidatorsFromAssemblyContaining del módulo.
        services.AddScoped<
            ICommandHandler<SetOrderBuyerAccountCommand, OrderDetailDto>,
            SetOrderBuyerAccountHandler>();
        services.AddScoped<
            ICommandHandler<RemoveOrderBuyerAccountCommand, OrderDetailDto>,
            RemoveOrderBuyerAccountHandler>();
        // «Enviar el pedido por WhatsApp»: el PDF del pedido con la plantilla propia del pedido.
        services.AddScoped<
            ICommandHandler<SendOrderCommand, OrderDetailDto>,
            SendOrderHandler>();
        // La fachada con la que Siigo manda la factura por WhatsApp, con las reglas de canal del envío del pedido.
        services.AddScoped<IInvoiceWhatsAppDelivery, InvoiceWhatsAppDelivery>();
        // «Descargar PDF» del pedido: el mismo documento del envío, como enlace firmado.
        services.AddScoped<
            ICommandHandler<ExportOrderPdfCommand, OrderPdfExportDto>,
            ExportOrderPdfHandler>();
        services.AddScoped<
            ICommandHandler<ConvertQuotationToOrderCommand, OrderDetailDto>,
            ConvertQuotationToOrderHandler>();
        services.AddScoped<
            ICommandHandler<AddOrderPaymentProofsCommand, OrderDto>,
            AddOrderPaymentProofsHandler>();
        services.AddScoped<
            ICommandHandler<AddOrderItemsCommand, OrderDetailDto>,
            AddOrderItemsHandler>();
        services.AddScoped<
            ICommandHandler<RemoveOrderPaymentProofCommand, OrderDto>,
            RemoveOrderPaymentProofHandler>();
        services.AddScoped<
            ICommandHandler<SaveOrderEditsCommand, OrderDetailDto>,
            SaveOrderEditsHandler>();
        services.AddScoped<
            IQueryHandler<PreviewOrderEditsQuery, OrderDetailDto>,
            PreviewOrderEditsHandler>();
        // «Reconocer este nombre» (spec de Shopify D-S25); el validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            ICommandHandler<RecognizeOrderCarrierCommand, OrderDetailDto>,
            RecognizeOrderCarrierHandler>();
        // Pedido manual y su cálculo previo (spec 2026-10-15 §5.2); el armador lo comparten con el
        // servicio de pedidos externos.
        services.AddScoped<OrderDraftBuilder>();
        services.AddScoped<
            ICommandHandler<CreateOrderCommand, OrderDetailDto>,
            CreateOrderHandler>();
        services.AddScoped<
            IQueryHandler<PreviewOrderQuery, OrderDetailDto>,
            PreviewOrderHandler>();
        // Pedidos desde integraciones (spec 2026-10-15 §5.4): el puerto que el adaptador de Shopify
        // consume; ningún consumidor referencia Modules.Quotations.Application.
        services.AddScoped<IExternalOrderWriter, ExternalOrderService>();
        // Spec 2026-11-18 §5.5: el pedido visto por un facturador externo (Siigo) y la pregunta «¿hay una factura externa abierta?» que
        // la marca manual hace antes de marcar. Quotations declara los dos puertos; el segundo lo implementa Bootstrapper sobre invoicing.invoices.
        services.AddScoped<IExternalOrderInvoicing, ExternalOrderInvoicingService>();
        // Tarjeta 676: la parte facturada y las retenciones de un cobro de proyecto.
        services.AddScoped<IExternalProjectInvoicing, ExternalProjectInvoicingService>();
        services.AddScoped<IExternalInvoiceStatus, InvoicingOpenInvoiceCheck>();
        // Spec 2026-11-21 §5.7: el pedido visto por una transportadora externa (Coordinadora). Sólo lectura: el pedido no cambia por tener guía.
        services.AddScoped<IExternalOrderShipping, ExternalOrderShippingService>();
        // Spec 2026-10-29 §8.3: el borrador de cotización sin sesión que pide un agente IA (create_quotation_draft); Ai lo
        // consume por un adaptador (AiQuotationDrafts).
        services.AddScoped<IExternalQuotationWriter, ExternalQuotationService>();
        // El puerto de la tienda pública hacia el motor de pedidos (spec de la tienda §5): cotiza el carrito y crea el
        // pedido al «Tomar». Store lo consume por un adaptador; no referencia Modules.Quotations.Application.
        services.AddScoped<IStoreOrderGateway, StoreOrderGateway>();
        // Mayorista fase 3: el pedido de la orden de compra vinculada (lo usa el adaptador de Compras) y el precio de lista del
        // distribuidor para la línea que el mayorista agrega al editar (D-5).
        services.AddScoped<IWholesaleOrderGateway, WholesaleOrderGateway>();
        services.AddScoped<IWholesaleLinePricing, QuotationsWholesaleLinePricing>();
        // Los pedidos del comprador de la tienda (spec 2026-11-09): listar, leer, anular y enlazar.
        services.AddScoped<IBuyerOrderGateway, BuyerOrderGateway>();
        // La limpieza de cotizaciones al borrar variantes (spec 2026-11-08): el puerto que consume un adaptador de
        // Bootstrapper dentro de la transacción de Catalog; nadie más referencia Modules.Quotations.Application.
        services.AddScoped<IQuotationVariantDeletion, QuotationVariantDeletion>();
        // La homologación de columnas del Excel de pedidos (spec 2026-09-24). A mano, como el
        // resto: un handler que falte compila, mapea su endpoint y falla recién en runtime con 500.
        services.AddScoped<
            IQueryHandler<GetOrdersExportLayoutQuery, OrdersExportLayoutDto>,
            GetOrdersExportLayoutHandler>();
        services.AddScoped<
            ICommandHandler<UpdateOrdersExportLayoutCommand, OrdersExportLayoutDto>,
            UpdateOrdersExportLayoutHandler>();
        // The tenant's minimum purchase (spec 2026-10-08, D7), registered by hand like the rest.
        services.AddScoped<
            IQueryHandler<GetQuotationSettingsQuery, QuotationSettingsDto>,
            GetQuotationSettingsHandler>();
        services.AddScoped<
            ICommandHandler<UpdateQuotationSettingsCommand, QuotationSettingsDto>,
            UpdateQuotationSettingsHandler>();
        // El contenido configurable del PDF (spec 2026-11-16 §4.2); el validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<IQueryHandler<GetPdfContentQuery, PdfContentDto>, GetPdfContentHandler>();
        services.AddScoped<ICommandHandler<UpdatePdfContentCommand, PdfContentDto>, UpdatePdfContentHandler>();
        // Los ajustes del pedido por tenant (spec 2026-11-10 §6); el validador entra con AddValidatorsFromAssemblyContaining.
        services.AddScoped<
            IQueryHandler<GetOrderSettingsQuery, OrderSettingsDto>,
            GetOrderSettingsHandler>();
        services.AddScoped<
            ICommandHandler<UpdateOrderSettingsCommand, OrderSettingsDto>,
            UpdateOrderSettingsHandler>();
        // Los canales de WhatsApp del tenant y su elección desde Configuración (spec 2026-10-21 §4.4, §5.2).
        services.AddScoped<
            IQueryHandler<GetWhatsAppChannelsQuery, WhatsAppChannelsDto>,
            GetWhatsAppChannelsHandler>();
        services.AddScoped<
            ICommandHandler<ChooseWhatsAppChannelCommand, WhatsAppChannelsDto>,
            ChooseWhatsAppChannelHandler>();
        // Transportadoras y el IVA del envío (spec 2026-10-17 §4.3), a mano como el resto.
        services.AddScoped<IQueryHandler<ListCarriersQuery, CarrierSettingsDto>, ListCarriersHandler>();
        services.AddScoped<ICommandHandler<CreateCarrierCommand, CarrierDto>, CreateCarrierHandler>();
        services.AddScoped<ICommandHandler<UpdateCarrierCommand, CarrierDto>, UpdateCarrierHandler>();
        services.AddScoped<ICommandHandler<SetCarrierActiveCommand, CarrierDto>, SetCarrierActiveHandler>();
        services.AddScoped<ICommandHandler<ReorderCarriersCommand, CarrierSettingsDto>, ReorderCarriersHandler>();
        services.AddScoped<ICommandHandler<SetFreightTaxRateCommand, CarrierSettingsDto>, SetFreightTaxRateHandler>();
        services.AddScoped<ICommandHandler<SetFreightChargeModesCommand, CarrierSettingsDto>, SetFreightChargeModesHandler>();
        services.AddScoped<IQueryHandler<GetShippingOptionsQuery, ShippingOptionsDto>, GetShippingOptionsHandler>();
        // Spec 794: el alta única de la cotización de proyecto, y duplicar.
        services.AddScoped<ProjectQuotationOpening>();
        services.AddScoped<
            ICommandHandler<DuplicateProjectQuotationCommand, ProjectQuotationDto>,
            DuplicateProjectQuotationHandler>();
        // Spec 2026-12-15 §2: la cotización de proyecto con plan, en las rutas de Proyectos. A mano, como el resto: un handler que falte
        // compila, mapea su endpoint y responde 500. Los validadores entran con AddValidatorsFromAssemblyContaining de abajo.
        services.AddScoped<
            ICommandHandler<CreateProjectQuotationCommand, ProjectQuotationDto>,
            CreateProjectQuotationHandler>();
        services.AddScoped<
            IQueryHandler<GetProjectQuotationQuery, ProjectQuotationDto>,
            GetProjectQuotationHandler>();
        services.AddScoped<
            ICommandHandler<UpdateProjectQuotationCommand, ProjectQuotationDto>,
            UpdateProjectQuotationHandler>();
        services.AddScoped<
            IQueryHandler<ListProjectQuotationsQuery, ProjectQuotationPage>,
            ListProjectQuotationsHandler>();
        services.AddScoped<
            ICommandHandler<SaveProjectScopeCommand, ProjectQuotationDto>,
            SaveProjectScopeHandler>();
        services.AddScoped<
            ICommandHandler<SubmitProjectScopeCommand, ProjectQuotationDto>,
            SubmitProjectScopeHandler>();
        services.AddScoped<
            ICommandHandler<ReturnProjectToEstimationCommand, ProjectQuotationDto>,
            ReturnProjectToEstimationHandler>();
        services.AddScoped<
            ICommandHandler<VoidProjectQuotationCommand, ProjectQuotationDto>,
            VoidProjectQuotationHandler>();
        services.AddScoped<
            IQueryHandler<ListProjectQuotationHistoryQuery, IReadOnlyList<QuotationHistoryEntryDto>>,
            ListProjectQuotationHistoryHandler>();
        // El precio del líder, su vista previa y «lista para enviar» (spec 2026-12-15 de precio).
        services.AddScoped<
            ICommandHandler<SaveProjectPricingCommand, ProjectQuotationDto>,
            SaveProjectPricingHandler>();
        services.AddScoped<
            IQueryHandler<PreviewProjectPricingQuery, ProjectPlanPricingDto>,
            PreviewProjectPricingHandler>();
        services.AddScoped<
            ICommandHandler<MarkProjectReadyCommand, ProjectQuotationDto>,
            MarkProjectReadyHandler>();
        // Aprobar a mano (spec 2026-12-15 de aprobación).
        services.AddScoped<
            ICommandHandler<ApproveProjectQuotationCommand, ProjectQuotationDto>,
            ApproveProjectQuotationHandler>();
        services.AddScoped<
            IQueryHandler<PreviewProjectApprovalQuery, ProjectPlanPricingDto>,
            PreviewProjectApprovalHandler>();
        // Enviar o reenviar por correo, con el enlace de aprobación del cliente (spec 2026-12-15 de envío).
        services.AddScoped<
            ICommandHandler<SendProjectQuotationCommand, ProjectQuotationDto>,
            SendProjectQuotationHandler>();
        // La página pública del cliente (spec 2026-12-15 de envío): consultar y aprobar por el enlace del correo, sin sesión.
        services.AddScoped<ProjectPublicResolver>();
        services.AddScoped<PublicProjectApprovals>();
        services.AddScoped<
            IQueryHandler<LookupPublicProjectQuotationQuery, PublicProjectQuotationDto>,
            LookupPublicProjectQuotationHandler>();
        services.AddScoped<
            ICommandHandler<ApprovePublicProjectQuotationCommand, PublicProjectQuotationDto>,
            ApprovePublicProjectQuotationHandler>();
        // Las respuestas del cliente sin aprobar (spec 792); sus validadores entran con el escaneo del módulo.
        services.AddScoped<PublicProjectClientResponses>();
        services.AddScoped<
            ICommandHandler<RequestPublicProjectQuotationChangesCommand, PublicProjectQuotationDto>,
            RequestPublicProjectQuotationChangesHandler>();
        services.AddScoped<
            ICommandHandler<RejectPublicProjectQuotationCommand, PublicProjectQuotationDto>,
            RejectPublicProjectQuotationHandler>();
        // El total que ve el cliente al marcar fases opcionales, sin escribir (tarjeta 529).
        services.AddScoped<
            IQueryHandler<PreviewPublicProjectQuotationQuery, PublicProjectQuotationPreviewDto>,
            PreviewPublicProjectQuotationHandler>();
        // Las empresas y cuentas que «Precio y pagos» ofrece (tarjeta 880).
        services.AddScoped<
            IQueryHandler<GetProjectBillingOptionsQuery, ProjectQuotationBillingOptionsDto>,
            GetProjectBillingOptionsHandler>();
        // Lo que ve el cliente y su PDF (spec 2026-12-15 de precio).
        services.AddScoped<
            IQueryHandler<GetProjectClientViewQuery, ProjectClientViewDto>,
            GetProjectClientViewHandler>();
        services.AddScoped<
            ICommandHandler<SaveProjectClientViewCommand, ProjectClientViewDto>,
            SaveProjectClientViewHandler>();
        services.AddScoped<
            ICommandHandler<ExportProjectQuotationPdfCommand, QuotationPdfExportDto>,
            ExportProjectQuotationPdfHandler>();
        // Las tareas que se generan desde la cotización (spec 2026-12-15 §2): se leen y se radican por IProjectQuotationTasks.
        services.AddScoped<
            IQueryHandler<ListProjectQuotationTasksQuery, ProjectQuotationTasksDto>,
            ListProjectQuotationTasksHandler>();
        services.AddScoped<
            ICommandHandler<CreateProjectQuotationTaskCommand, ProjectQuotationTaskDto>,
            CreateProjectQuotationTaskHandler>();
        // Los comentarios del hilo y sus archivos (D-14).
        services.AddScoped<
            IQueryHandler<ListProjectCommentsQuery, IReadOnlyList<ProjectQuotationCommentDto>>,
            ListProjectCommentsHandler>();
        services.AddScoped<
            ICommandHandler<AddProjectCommentCommand, ProjectQuotationCommentDto>,
            AddProjectCommentHandler>();
        services.AddScoped<
            ICommandHandler<OpenProjectCommentAttachmentCommand, ProjectCommentAttachmentSessionDto>,
            OpenProjectCommentAttachmentHandler>();
        services.AddScoped<
            ICommandHandler<CompleteProjectCommentAttachmentCommand, ProjectCommentAttachmentStatusDto>,
            CompleteProjectCommentAttachmentHandler>();
        services.AddScoped<
            IQueryHandler<GetProjectCommentFileDownloadQuery, ProjectCommentDownloadDto>,
            GetProjectCommentFileDownloadHandler>();
        services.AddScoped<ProjectQuotationComposer>();
        // Spec 796: qué aviso del seguimiento toca hoy, y marcarlo y publicarlo una sola vez.
        services.AddScoped<ProjectQuotationFollowUpReader>();
        services.AddScoped<ProjectQuotationFollowUpNotifier>();
        services.AddValidatorsFromAssemblyContaining<CreateQuotationValidator>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Quotations: conectan el módulo con otros módulos o con el host, que Quotations no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddQuotationsModuleAdapters(this IServiceCollection services)
    {
        // Spec 2026-11-24 §11.1.4: la otra dirección, Quotations → Shopify: «Editar pedido» pregunta si Shopify puede recibir la
        // dirección antes de guardarla.
        services.AddScoped<IExternalOrderDeliveryCheck, ExternalOrderDeliveryCheck>();
        // El pedido congela el mismo costo con su propio puerto (spec costo de producto §4.3); mismo adaptador.
        services.AddScoped<IOrderVariantCostLookup, CatalogVariantCostLookup>();

        // Spec 2026-12-15 de envío: la cotización de proyecto al cliente por correo, el enlace de aprobación sobre la base de la SPA y
        // el logo público de la página del cliente, sobre Notifications, Tenancy y Storage, que Quotations no ve.
        services.AddScoped<IProjectQuotationEmail, ProjectQuotationEmailSender>();
        services.AddScoped<IProjectApprovalUrls, ProjectApprovalUrls>();
        services.AddScoped<IProjectQuotationBranding, ProjectQuotationBranding>();
        // Spec 796: los días hábiles del aviso de «sin respuesta», sobre el calendario de Soporte y el país de Tenancy.
        services.AddScoped<IQuotationsBusinessCalendar, QuotationsBusinessCalendar>();

        // Y entre `quotations` y `storage`, para el Excel de las exportaciones asíncronas.
        services.AddScoped<IExportFileStorage, ExportFileStorage>();
        services.AddScoped<IQuotationPdfStorage, QuotationPdfStorage>();
        services.AddScoped<IQuotationPdfProvider, QuotationPdfProvider>();
        services.AddScoped<IOrderPdfProvider, OrderPdfProvider>();

        // Decisión 9 del spec 2026-09-19: el PDF lee el logo del tenant por Tenancy (el
        // LogoFileId vigente) y Storage (los bytes del original privado).
        services.AddScoped<IQuotationLogoLookup, QuotationTenantLogoLookup>();

        // Mismo patron (CAT-05) entre `quotations` y `customers`/`catalog`: ninguno referencia al
        // otro directo — QuotationsLayerTests.ApplicationOnlyReferencesTenancyAmongTheBusinessModules
        // lo impide a proposito — y el composition root cablea los puertos que declara
        // `quotations` contra los repositorios que ya registraron AddCustomersInfrastructure y
        // AddCatalogInfrastructure.
        // El cliente y la empresa que leen los adaptadores de abajo se memoizan por request en un solo lugar: sin él, la
        // misma fila viaja una vez por adaptador.
        services.AddScoped<QuotationRequestMemo>();
        services.AddScoped<IQuotationCustomerLookup, QuotationCustomerLookup>();
        services.AddScoped<IQuotationAdvisorLookup, QuotationAdvisorLookup>();
        // Spec 2026-12-15 §2: los roles y las tarifas de Proyectos para estimar y sugerir (Quotations no referencia Projects), y la regla
        // «miembro elegible de Proyectos» (spec 2026-12-19) para el líder y el estimador, en `QuotationProjectMembers`.
        services.AddScoped<IProjectRoleDirectory, ProjectRoleDirectory>();
        // Tarjeta 575, D-3: el proyecto que nació de la cotización, para el detalle (Quotations no referencia Projects).
        services.AddScoped<IQuotationProjectLookup, QuotationProjectLookup>();
        // Spec 2026-12-15 de precio: los tipos de servicio de Proyectos para facturar cada ítem (Quotations no referencia Projects).
        services.AddScoped<IProjectServiceTypeDirectory, ProjectServiceTypeDirectory>();
        // Spec 2026-12-15 §2: las tareas de una cotización de proyecto sobre el motor de Soporte (Quotations no referencia Support).
        services.AddScoped<IProjectQuotationTasks, ProjectQuotationTasks>();
        services.AddScoped<IQuotationProjectMembers, QuotationProjectMembers>();
        // Spec 2026-12-15 §2: los adjuntos de los comentarios de una cotización de proyecto sobre la subida sin miembro de Storage
        // (Quotations no referencia Storage). El dueño del archivo es la cotización.
        services.AddScoped<IProjectCommentAttachmentStorage, ProjectCommentAttachmentStorage>();
        services.AddScoped<IQuotationProductLookup, QuotationProductLookup>();
        services.AddScoped<IOrderAvailableQuantityLookup, OrderAvailableQuantityLookup>();
        services.AddScoped<IQuotationCompanyLookup, QuotationCompanyLookup>();
        // Lo que ofrece «Precio y pagos» de la cotización de proyecto (tarjeta 880): la regla compartida de cuentas de cobro.
        services.AddScoped<IProjectQuotationBillingOptions, ProjectQuotationBillingOptions>();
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
        return services;
    }

    /// <summary>Los permisos de Quotations, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddQuotationsModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            QuotationsPermissions.QuotationRead,
            "Leer cotizaciones",
            "Permite consultar el listado y el detalle de las cotizaciones del tenant.",
            "Quotations",
            "low",
            RequiredModules: [ModuleKeys.Quotations])
        {
            Shape = new("quotations.quotation", "Cotizaciones", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            QuotationsPermissions.QuotationManage,
            "Gestionar cotizaciones",
            "Permite crear y editar cotizaciones en borrador, incluidas sus lineas de producto.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Quotations])
        {
            Shape = new("quotations.quotation", "Cotizaciones", "manage"),
        });
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderRead,
            "Leer pedidos",
            "Permite consultar el pedido convertido de una cotización.",
            "Quotations",
            "low",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderManage,
            "Gestionar pedidos",
            "Permite convertir una cotización enviada en pedido, con sus comprobantes de pago.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "manage"),
        });
        // Aparte de OrderManage: quien carga los comprobantes (el asesor) no es quien verifica la plata.
        // Spec 2026-11-10 §7: la constante y el valor siguen; cambia lo que significa y su nombre visible.
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderApprove,
            "Marcar pedidos como pagados",
            "Permite marcar un pedido como pagado, deshacerlo y quitar comprobantes de un pedido pagado.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "mark_paid"),
        });
        // High y sólo en admin, mismo criterio que TaxRateManage: revierte un pedido que otra
        // persona ya registró (spec 2026-11-10: abierto, sin preparar ni facturar).
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderCancel,
            "Anular pedidos",
            "Permite anular un pedido abierto que no esté preparado ni facturado, con un motivo obligatorio.",
            "Quotations",
            "high",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "void"),
        });
        // Medium, igual que marcar pagado: sólo cambia la marca del pedido, no emite ni anula nada fuera
        // de QEP (spec 2026-10-05). Exigir el pago antes es el ajuste RequireFullPaymentToInvoice (spec 2026-11-10).
        services.AddSingleton(new PermissionDefinition(
            OrdersPermissions.OrderInvoice,
            "Facturar pedidos",
            "Permite marcar un pedido como facturado y revertir esa marca. Si antes debe estar pagado lo decide el ajuste del pedido de cada tenant.",
            "Quotations",
            "medium",
            RequiredModules: [ModuleKeys.Orders])
        {
            Shape = new("quotations.order", "Pedidos", "invoice"),
        });
        return services;
    }

    /// <summary>Las políticas de Quotations: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddQuotationsModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddQuotationsModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            // Leer los canales de WhatsApp: gestionar cotizaciones o pedidos (spec 2026-11-09 D8: quien manda pedidos pregunta por el
            // canal) o actualizar la configuración (decisión del owner 2026-10-25). RequireClaim con varios valores deja pasar a quien
            // tenga cualquiera.
            .AddPolicy(
                QuotationsPolicies.WhatsAppChannelsRead,
                policy =>
                {
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(
                        QepClaimTypes.Permission, QuotationsPermissions.QuotationManage, OrdersPermissions.OrderManage, TenancyPermissions.SettingsUpdate);
                })
            // Leer las opciones de envio: leer cotizaciones o leer pedidos. Un tenant que oculta cotizaciones pierde
            // QuotationRead por el modulo (ModuleEntitlementMask), asi que sin OrderRead aqui su formulario de pedido
            // no podria dibujar la entrega.
            .AddPolicy(
                QuotationsPolicies.ShippingOptionsRead,
                policy =>
                {
                    policy.RequireAuthenticatedUser();
                    policy.RequireClaim(
                        QepClaimTypes.Permission, QuotationsPermissions.QuotationRead, OrdersPermissions.OrderRead);
                })
            // La otra mitad del permiso, para los dos de Quotations. Sin esta politica
            // RequireAuthorization no resuelve y el sintoma es 500, no 403 — mismo gotcha que
            // TaxRateRead/TaxRateManage y ClassificationRead/ClassificationManage.
            .AddPolicy(
                QuotationsPermissions.QuotationRead,
                policy => AddPermissionRequirement(policy, QuotationsPermissions.QuotationRead))
            .AddPolicy(
                QuotationsPermissions.QuotationManage,
                policy => AddPermissionRequirement(policy, QuotationsPermissions.QuotationManage))
            // La otra mitad del permiso, para los de Orders -- mismo gotcha.
            .AddPolicy(
                OrdersPermissions.OrderRead,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderRead))
            .AddPolicy(
                OrdersPermissions.OrderManage,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderManage))
            .AddPolicy(
                OrdersPermissions.OrderApprove,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderApprove))
            .AddPolicy(
                OrdersPermissions.OrderCancel,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderCancel))
            .AddPolicy(
                OrdersPermissions.OrderInvoice,
                policy => AddPermissionRequirement(policy, OrdersPermissions.OrderInvoice));
}
