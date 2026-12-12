using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Quotations.Application;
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
        // la marca manual hace antes de marcar. Quotations declara los dos puertos; el segundo lo implementa Bootstrapper sobre siigo.invoices.
        services.AddScoped<IExternalOrderInvoicing, ExternalOrderInvoicingService>();
        services.AddScoped<IExternalInvoiceStatus, SiigoOpenInvoiceCheck>();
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
        services.AddValidatorsFromAssemblyContaining<CreateQuotationValidator>();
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
