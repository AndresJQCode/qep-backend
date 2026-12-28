using BuildingBlocks.Application;
using BuildingBlocks.Application.RichText;
using BuildingBlocks.Infrastructure.RichText;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Quotations.Application;
using Modules.Quotations.Infrastructure.Excel;
using Modules.Quotations.Infrastructure.Expiration;
using Modules.Quotations.Infrastructure.Exports;
using Modules.Quotations.Infrastructure.FollowUp;
using Modules.Quotations.Infrastructure.Messaging;
using Modules.Quotations.Infrastructure.Pdf;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Quotations.Infrastructure.Retention;
using Modules.Quotations.Infrastructure.Whatsapp;

namespace Modules.Quotations.Infrastructure;

public static class QuotationsInfrastructureExtensions
{
    public static IServiceCollection AddQuotationsInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<QuotationsDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "quotations")));

        services.AddScoped<IQuotationRepository, QuotationRepository>();
        // Spec 2026-12-15 §2: los comentarios de la cotización de proyecto con plan, en tablas propias.
        services.AddScoped<IProjectQuotationCommentRepository, ProjectQuotationCommentRepository>();
        // Spec 2026-12-15 de envío: los enlaces de aprobación (sólo el hash del token), en su tabla propia.
        services.AddScoped<IProjectApprovalLinkRepository, ProjectApprovalLinkRepository>();
        services.AddScoped<IQuotationsUnitOfWork, QuotationsUnitOfWork>();
        // Spec 903 §3.2: la cola de borradores por actualizar desde el catálogo.
        services.AddScoped<IDraftCatalogRefreshQueue, DraftCatalogRefreshQueue>();
        // Spec 796: las candidatas del seguimiento de cotizaciones de proyecto y la marca de cada aviso.
        services.AddScoped<IProjectQuotationFollowUpStore, ProjectQuotationFollowUpStore>();
        // Spec 2026-12-08: lo que el alta siembra y la eliminación de una empresa borra.
        services.AddScoped<ITenantDataPurger, QuotationsTenantDataPurger>();
        // Spec 2026-12-09 §2.5: suelta el vínculo de los pedidos mayoristas de otra empresa cuando se elimina el distribuidor.
        services.AddScoped<WholesaleBuyerRelease>();
        // Spec 2026-11-08: el SQL del borrado de producto sobre las líneas de cotizaciones y pedidos.
        services.AddScoped<IDeletedVariantLineStore, DeletedVariantLineStore>();
        // Escribe fuera de la transaccion del request, con un DbContext propio que arma con
        // los DbContextOptions que registro AddDbContext. Ver IQuotationSendFailureLog.
        services.AddScoped<IQuotationSendFailureLog, QuotationSendFailureLog>();
        services.AddScoped<IQuotationAuditPublisher, QuotationAuditPublisher>();
        // Tarjeta 604, D-2: auditoría atómica propia (nunca el IAuditRecorder de Tenancy: su DbContext no lo guarda este módulo).
        services.AddScoped<IQuotationAuditRecorder, QuotationAuditRecorder>();
        // La cola de exportaciones (spec 2026-09-12): la tabla, la toma con SKIP LOCKED y los dos
        // eventos para Notifications. El runner que los usa se registra en Bootstrapper.
        services.AddScoped<IExportJobQueue, ExportJobQueue>();
        services.AddScoped<IExportEventPublisher, ExportJobEventPublisher>();
        // Spec 2026-09-16, D9: el aviso a Storage de que un pedido adjuntó comprobantes públicos.
        services.AddScoped<IOrderPaymentProofEventPublisher, OrderPaymentProofEventPublisher>();
        // Spec 2026-10-13 §4.5: enviada, convertida y pedido anulado, para Pipeline. En la misma unidad de trabajo que el cambio.
        services.AddScoped<IQuotationLifecycleEventPublisher, QuotationLifecycleEventPublisher>();
        services.AddHostedService<ExportJobWorker>();
        // Spec WMS T7 §5.6 (D-25): el primer consumidor del outbox de Quotations (wms.outbound.packed.v1), con su inbox y su worker.
        services.AddSingleton<QuotationsMetrics>();
        services.AddSingleton<QuotationsWmsEventsProcessor>();
        services.AddHostedService<QuotationsWmsEventsWorker>();
        services.AddSingleton<QuotationsSupportEventsProcessor>();
        services.AddHostedService<QuotationsSupportEventsWorker>();
        // Spec 901: los borradores siguen los datos tributarios de su cliente.
        services.AddSingleton<QuotationsCustomerEventsProcessor>();
        services.AddHostedService<QuotationsCustomerEventsWorker>();
        // Spec 903: los borradores siguen el precio y el impuesto del catálogo.
        services.AddSingleton<QuotationsCatalogEventsProcessor>();
        services.AddSingleton<DraftCatalogRefreshProcessor>();
        services.AddHostedService<QuotationsCatalogEventsWorker>();
        // Sin estado: una instancia por proceso alcanza. Cada export crea su propio temporal.
        services.AddSingleton<IExportWorkbookWriter, OpenXmlExportWorkbookWriter>();
        services.AddScoped<IQuotationNumberGenerator, QuotationNumberGenerator>();
        // Spec 2026-09-17: el formato del número es un dato por tenant. Scoped porque lee por el
        // DbContext del request, igual que los generadores de consecutivo.
        services.AddScoped<IDocumentNumberingFormatLookup, DocumentNumberingFormatLookup>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        // Spec 2026-12-05 §3.4: el adaptador real lo registra Bootstrapper (después, con AddScoped, y gana); éste es el
        // respaldo para que la lista de pedidos resuelva su handler sin él.
        services.TryAddScoped<IOrderStoreNameLookup, UnresolvedOrderStoreNameLookup>();
        services.AddScoped<IOrderNumberGenerator, OrderNumberGenerator>();
        // El layout de columnas del Excel de pedidos (spec 2026-09-24): lo leen el PUT/GET del
        // tenant y el processor, cada uno en su scope.
        services.AddScoped<IOrdersExportLayoutRepository, OrdersExportLayoutRepository>();
        // The tenant's minimum purchase (spec 2026-10-08, D7): read by the recalculation and the
        // response composer, written by PUT /quotations/settings, all on the request's DbContext.
        services.AddScoped<IQuotationSettingsStore, QuotationSettingsStore>();
        // El contenido configurable del PDF (spec 2026-11-16 §5.1): lo leen el GET y el PDF, lo escribe el PUT.
        services.AddScoped<IPdfContentStore, PdfContentStore>();
        // Sin estado (cada llamada arma su saneador): una instancia por proceso alcanza. El lector convierte lo saneado en bloques
        // para la plantilla del PDF (spec §5.3).
        services.AddSingleton<IRichTextSanitizer, RichTextHtmlSanitizer>();
        services.AddSingleton<IRichTextReader, RichTextHtmlReader>();
        // La conexión de WhatsApp que el tenant eligió (spec 2026-10-21 D5–D10): la lee y la guarda el envío.
        services.AddScoped<IWhatsAppChannelChoiceStore, WhatsAppChannelChoiceStore>();
        // Spec 2026-12-11 §2: el lease que impide que dos envíos del mismo documento manden dos mensajes.
        services.AddScoped<IDocumentSendLeases, DocumentSendLeases>();
        // Las transportadoras del tenant (spec 2026-10-17 §4).
        services.AddScoped<ICarrierRepository, CarrierRepository>();
        // Sonda que Identity consulta antes de borrar un usuario huérfano (OrphanUserCleanupWorker).
        services.AddScoped<IUserReferenceProbe, QuotationUserReferenceProbe>();
        // Sonda que Storage consulta antes de purgar un comprobante en staging (spec 2026-09-16, D11).
        services.AddScoped<IFileReferenceProbe, OrderPaymentProofFileReferenceProbe>();
        // Sonda que Storage consulta antes de borrar un objeto huérfano de payment-proofs/ (D12).
        services.AddScoped<IPublicObjectReferenceProbe, OrderPaymentProofPublicObjectReferenceProbe>();

        var section = configuration.GetSection(QuotationsOptions.SectionName);
        services.AddOptions<QuotationsOptions>().Bind(section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<QuotationsOptions>, QuotationsOptionsValidator>();
        services.AddScoped<IQuotationExpirationProcessor, QuotationExpirationProcessor>();
        services.AddHostedService<QuotationExpirationWorker>();
        // Spec 796: los avisos al líder de las cotizaciones de proyecto enviadas.
        services.AddHostedService<ProjectQuotationFollowUpWorker>();
        // Spec 2026-12-05 §5 (D-10): la IP del navegador vive 180 días.
        services.AddScoped<IOrderBrowserIpPurgeProcessor, OrderBrowserIpPurgeProcessor>();
        services.AddHostedService<OrderBrowserIpPurgeWorker>();

        AddPdfRenderer(services);
        AddWhatsAppSender(services);

        return services;
    }

    /// <summary>
    /// Igual que `AddWhatsAppSender`, sin registro condicional ni no-op: no
    /// existe un PDF de mentira que sirva. Sin la key, `qcode-pdf` responde 401 y el envío
    /// falla con `quotation.pdf.render_failed` — ruidoso y rastreable, que es lo que se
    /// quiere. En producción `QuotationsOptionsValidator` ni siquiera deja arrancar.
    /// </summary>
    private static void AddPdfRenderer(IServiceCollection services) =>
        // Sin estado: arma la petición y delega en IQCodePdfClient (BuildingBlocks), que trae el transporte, el tope de 30 s por
        // llamada y la política de error.
        services.AddSingleton<IQuotationPdfRenderer>(sp =>
            new QCodePdfRenderer(
                sp.GetRequiredService<BuildingBlocks.Application.Pdf.IQCodePdfClient>(),
                sp.GetRequiredService<IOptions<QuotationsOptions>>()));

    /// <summary>
    /// Zenvia sin cuenta propia: el token, el número y las plantillas llegan en cada envío
    /// como el canal del tenant (plan 2026-10-21). No hay sender de log ni cuenta global: sin canal el
    /// envío responde `quotation.whatsapp.no_channel`, y las pruebas registran dobles sólo en su host
    /// (spec 2026-10-21 D18). El puerto de Meta (<see cref="IMetaWhatsAppSender"/>) lo registra Bootstrapper.
    /// </summary>
    private static void AddWhatsAppSender(IServiceCollection services)
    {
        // `new HttpClient()` directo, sin `IHttpClientFactory` — mismo criterio que
        // `InfobipEmailChannel` en Notifications, el único otro cliente HTTP saliente del backend.
        services.AddSingleton<IZenviaWhatsAppSender>(sp =>
            new ZenviaWhatsAppSender(
                new HttpClient(),
                sp.GetRequiredService<IOptions<QuotationsOptions>>(),
                sp.GetRequiredService<ILogger<ZenviaWhatsAppSender>>()));

        // El Strategy por proveedor (spec 2026-10-21 D17). Scoped: el puerto de Meta cruza a Mensajería y usa el
        // DbContext del request.
        services.AddScoped<IWhatsAppSender, WhatsAppSenderRouter>();
    }
}
