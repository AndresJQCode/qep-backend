using Amazon.Runtime;
using Amazon.S3;
using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Storage.Application;
using Modules.Storage.Infrastructure.ChatbotMedia;
using Modules.Storage.Infrastructure.HrDocuments;
using Modules.Storage.Infrastructure.Imaging;
using Modules.Storage.Infrastructure.ObjectStorage;
using Modules.Storage.Infrastructure.PaymentProofs;
using Modules.Storage.Infrastructure.Persistence;
using Modules.Storage.Infrastructure.ProductImages;
using Modules.Storage.Infrastructure.Scanning;
using Modules.Storage.Infrastructure.TemplateImages;
using Modules.Storage.Infrastructure.UnreferencedFiles;

namespace Modules.Storage.Infrastructure;

public static class StorageInfrastructureExtensions
{
    public static IServiceCollection AddStorageInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("QepDatabase")
            ?? throw new InvalidOperationException(
                "Connection string 'QepDatabase' is required.");

        services.AddDbContext<StorageDbContext>(options =>
            options.UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable(
                    "__ef_migrations_history",
                    "storage")));

        var section = configuration.GetSection(StorageOptions.SectionName);
        services.AddOptions<StorageOptions>().Bind(section).ValidateOnStart();
        services.AddSingleton<IValidateOptions<StorageOptions>, StorageOptionsValidator>();

        services.AddScoped<IFileResourceRepository, FileResourceRepository>();
        services.AddScoped<IStorageUnitOfWork, StorageUnitOfWork>();
        services.AddScoped<IStorageAuditPublisher, StorageAuditPublisher>();
        // Decisión 5 del spec 2026-09-19: copiar+rollback al bucket público, compartido por
        // PublishFileHandler/SoftDeleteFileHandler y por el adaptador de logo del tenant
        // (Bootstrapper). Scoped como el repositorio: sin estado propio entre requests.
        services.AddScoped<FilePublication>();
        // Spec 2026-12-08: la eliminación de una empresa borra sus archivos de los dos buckets y sus filas.
        services.AddScoped<FileObjectPurge>();
        services.AddScoped<ITenantDataPurger, StorageTenantDataPurger>();
        // Sonda que Identity consulta antes de borrar un usuario huérfano (OrphanUserCleanupWorker).
        services.AddScoped<IUserReferenceProbe, FileUserReferenceProbe>();
        // Spec 2026-09-16, D12: un objeto público que un archivo tiene como PublicStorageKey no es
        // huérfano.
        services.AddScoped<IPublicObjectReferenceProbe, FilePublicObjectReferenceProbe>();
        services.AddSingleton<IFileContentInspector, FileContentInspector>();
        // Spec 2026-12-03, R0: los dos piden su perfil al motor compartido (IImageOptimizer), que registra Bootstrapper; Storage ya no
        // conoce ImageSharp. Sin estado propio, una instancia por proceso alcanza.
        services.AddSingleton<IImageVariantGenerator, ThumbnailVariantGenerator>();
        services.AddSingleton<IUploadedImageProcessor, UploadedImageProcessor>();
        services.AddSingleton<IFileScanner>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<StorageOptions>>();
            return options.Value.ClamAv.Enabled
                ? new ClamAvFileScanner(options)
                : new NoopFileScanner();
        });
        services.AddSingleton<IAmazonS3>(CreateR2Client);
        services.AddSingleton<IObjectStorage, R2ObjectStorage>();
        services.AddSingleton<IPublicObjectStorage, R2PublicObjectStorage>();
        // Spec 2026-09-16, D11: el barrido sale del worker para poder probarlo.
        services.AddScoped<IStagingCleanupProcessor, StagingCleanupProcessor>();
        services.AddHostedService<StagingCleanupWorker>();
        // Spec 2026-09-16, D9: borra el temporal de cada comprobante adjuntado y registra el movimiento.
        services.AddScoped<IPaymentProofMoveProcessor, PaymentProofMoveProcessor>();
        // Spec 2026-09-16, D19: borra y purga lo que un pedido suelta. Lo corre PaymentProofMoveWorker,
        // después del movimiento.
        services.AddScoped<IPaymentProofDetachProcessor, PaymentProofDetachProcessor>();
        services.AddHostedService<PaymentProofMoveWorker>();
        // Spec 2026-11-08: purga las fotos de producto que Catalog soltó (las quitó un PUT o las arrastró un borrado).
        services.AddScoped<IProductImageReleaseProcessor, ProductImageReleaseProcessor>();
        services.AddHostedService<ProductImageReleaseWorker>();
        // Spec 2026-11-17: despublica y borra la imagen de encabezado de una plantilla que Messaging soltó, con reintentos.
        services.AddScoped<ITemplateHeaderImageReleaseProcessor, TemplateHeaderImageReleaseProcessor>();
        services.AddHostedService<TemplateHeaderImageReleaseWorker>();
        // Spec 2026-11-18 («Lifecycle»): suelta los archivos de los bloques «Mensaje» de un chatbot que Automations borró, salvo los que
        // otro chatbot, una plantilla guardada o la bandeja todavía usan (IChatbotMediaReferences, de Bootstrapper).
        services.AddScoped<IChatbotMediaReleaseProcessor, ChatbotMediaReleaseProcessor>();
        services.AddHostedService<ChatbotMediaReleaseWorker>();
        // Spec 2026-11-26 («PDF del registro eliminado»): purga los PDF que Hr soltó y ya no usa. IHrDocumentReferences lo registra
        // Bootstrapper y es obligatorio para HrDocumentPurge: sin él el contenedor no se arma y nada se borra (falla cerrado).
        services.AddScoped<IHrDocumentPurgeStore, HrDocumentPurgeStore>();
        services.AddScoped<HrDocumentPurge>();
        services.AddSingleton<HrDocumentReleaseProcessor>();
        services.AddSingleton<IHrDocumentReleaseProcessor>(provider => provider.GetRequiredService<HrDocumentReleaseProcessor>());
        services.AddHostedService<HrDocumentReleaseWorker>();
        // Spec 2026-11-17, «Closing the residual gaps», y 2026-11-18 («Lifecycle»): una vez al día suelta los archivos de sistema de más
        // de 24 h que ya nadie usa, un barrido por dueño. ITemplateImageReferences e IChatbotMediaReferences los registra Bootstrapper
        // (Storage no conoce a Messaging ni a Automations). Cada barrido también se registra por su tipo para que las pruebas lo corran solo.
        services.AddScoped<IUnreferencedFileCandidates, UnreferencedFileCandidates>();
        services.AddScoped<UnreferencedFileReleaser>();
        services.AddScoped<TemplateHeaderImageSweep>();
        services.AddScoped<IUnreferencedFileSweep>(provider => provider.GetRequiredService<TemplateHeaderImageSweep>());
        services.AddScoped<ChatbotMediaSweep>();
        services.AddScoped<IUnreferencedFileSweep>(provider => provider.GetRequiredService<ChatbotMediaSweep>());
        // Spec 2026-11-28: los PDF de RRHH huérfanos; purga con la misma HrDocumentPurge del consumidor del aviso.
        services.AddScoped<HrDocumentOrphanSweep>();
        services.AddScoped<IUnreferencedFileSweep>(provider => provider.GetRequiredService<HrDocumentOrphanSweep>());
        // Spec 2026-12-14 (incapacidades y licencias): el Soporte que ninguna Solicitud nombra se purga, no queda Deleted.
        // ILeaveAttachmentReferences lo registra Bootstrapper (Storage no conoce a Payroll).
        services.AddScoped<LeaveAttachmentSweep>();
        services.AddScoped<IUnreferencedFileSweep>(provider => provider.GetRequiredService<LeaveAttachmentSweep>());
        // IClientPurchaseOrderFileReferences lo registra Bootstrapper (Storage no conoce a Proyectos).
        services.AddScoped<ClientPurchaseOrderFileSweep>();
        services.AddScoped<IUnreferencedFileSweep>(provider => provider.GetRequiredService<ClientPurchaseOrderFileSweep>());
        services.AddHostedService<UnreferencedFileSweepWorker>();
        // Spec 2026-09-16, D12: la reconciliación de payment-proofs/, en modo solo-registrar hasta
        // que alguien apague Storage:PaymentProofOrphanCleanup:DryRun.
        services.AddScoped<IPaymentProofOrphanCleanupProcessor, PaymentProofOrphanCleanupProcessor>();
        services.AddHostedService<PaymentProofOrphanCleanupWorker>();

        return services;
    }

    private static IAmazonS3 CreateR2Client(IServiceProvider serviceProvider)
    {
        var r2 = serviceProvider.GetRequiredService<IOptions<StorageOptions>>().Value.R2;
        var endpoint = string.IsNullOrWhiteSpace(r2.Endpoint)
            ? $"https://{r2.AccountId}.r2.cloudflarestorage.com"
            : r2.Endpoint;
        var config = new AmazonS3Config
        {
            ServiceURL = endpoint,
            ForcePathStyle = true,
            AuthenticationRegion = "auto",
            // AWSSDK.S3 v4 calcula un checksum CRC32 y lo manda en un trailer HTTP salvo que se
            // le pida lo contrario. R2 no implementa trailers y responde 500
            // "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER not implemented". Va acá y no en una
            // variable de entorno porque el destino es R2 siempre (ADR 0020): que la aplicación
            // funcione contra su único almacenamiento no puede depender de que alguien recuerde
            // exportar algo antes de arrancar.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };
        var credentials = new BasicAWSCredentials(r2.AccessKeyId, r2.SecretAccessKey);
        return new AmazonS3Client(credentials, config);
    }
}
