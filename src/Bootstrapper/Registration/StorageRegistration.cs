using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Modules.Authorization.Application;
using Modules.Storage.Application;
using static Bootstrapper.Registration.AuthorizationRegistration;

namespace Bootstrapper.Registration;

/// <summary>
/// Registro del módulo Storage en el composition root. `AddQepPlatform` llama cada método en el orden que fija su propio comentario.
/// </summary>
internal static class StorageRegistration
{
    /// <summary>Casos de uso y validadores de Storage, registrados a mano uno por uno: un caso de uso que se olvide compila, mapea su endpoint y responde 500, no 404.</summary>
    internal static IServiceCollection AddStorageModule(this IServiceCollection services)
    {
        services.AddScoped<
            ICommandHandler<CreateUploadSessionCommand, UploadSessionDto>,
            CreateUploadSessionHandler>();
        services.AddScoped<
            ICommandHandler<CompleteUploadCommand, FileResourceDto>,
            CompleteUploadHandler>();
        // Soporte fase 3 (plan F31): la subida sin miembro. No es un handler ni tiene endpoint en Storage: la usa sólo el adaptador de
        // Soporte en Bootstrapper (SupportAttachmentStorage).
        services.AddScoped<IStorageSystemUploads, StorageSystemUploads>();
        services.AddScoped<
            ICommandHandler<CancelUploadCommand, CancelUploadResult>,
            CancelUploadHandler>();
        services.AddScoped<
            ICommandHandler<UpdateFileMetadataCommand, FileResourceDto>,
            UpdateFileMetadataHandler>();
        services.AddScoped<
            ICommandHandler<IssueDownloadUrlCommand, DownloadUrlDto>,
            IssueDownloadUrlHandler>();
        services.AddScoped<
            ICommandHandler<SoftDeleteFileCommand, Modules.Storage.Application.SoftDeleteResult>,
            SoftDeleteFileHandler>();
        services.AddScoped<
            ICommandHandler<PublishFileCommand, FileResourceDto>,
            PublishFileHandler>();
        services.AddScoped<
            ICommandHandler<UnpublishFileCommand, FileResourceDto>,
            UnpublishFileHandler>();
        services.AddScoped<
            IQueryHandler<ListFilesQuery, PagedFilesDto>,
            ListFilesHandler>();
        return services;
    }

    /// <summary>Adaptadores de Bootstrapper de Storage: conectan el módulo con otros módulos o con el host, que Storage no ve. El orden en que `AddQepPlatform` los llama importa; lo explican los comentarios de allá.</summary>
    internal static IServiceCollection AddStorageModuleAdapters(this IServiceCollection services)
    {
        services.AddScoped<IChatbotMediaProcessing, ChatbotMediaProcessing>();
        // Y al revés, para el barrido diario de Storage: qué imágenes de encabezado usa todavía una plantilla.
        services.AddScoped<ITemplateImageReferences, TemplateImageReferences>();
        // Y los archivos de chatbot (spec 2026-11-18): en uso mientras los nombre un chatbot, una versión, una plantilla guardada o un
        // mensaje de la bandeja.
        services.AddScoped<IChatbotMediaReferences, ChatbotMediaReferences>();
        // Y los PDF de empleados (spec 2026-11-26): en uso mientras los nombre una de las cinco tablas de Hr del tenant. Es obligatorio
        // para la purga de Storage (HrDocumentPurge): sin él, el contenedor no se arma y nada se borra.
        services.AddScoped<IHrDocumentReferences, HrDocumentReferences>();
        // Spec 2026-12-14: qué Soportes de la incapacidad siguen nombrados por una Solicitud.
        services.AddScoped<ILeaveAttachmentReferences, LeaveAttachmentReferences>();
        services.AddScoped<IClientPurchaseOrderFileReferences, ClientPurchaseOrderFileReferences>();
        return services;
    }

    /// <summary>Los permisos de Storage, tal como el catálogo de roles los lee: el orden entre módulos es el de las definiciones de `AddAuthorizationCapability`.</summary>
    internal static IServiceCollection AddStorageModulePermissions(this IServiceCollection services)
    {
        services.AddSingleton(new PermissionDefinition(
            StoragePermissions.FileUpload,
            "Subir archivos",
            "Permite crear sesiones de carga y completar uploads.",
            "Storage",
            "medium",
            RequiredModules: [])
        {
            Shape = new("storage.file", "Archivos", "upload"),
        });
        services.AddSingleton(new PermissionDefinition(
            StoragePermissions.FileRead,
            "Leer archivos",
            "Permite solicitar URLs de descarga.",
            "Storage",
            "medium",
            RequiredModules: [])
        {
            Shape = new("storage.file", "Archivos", "read"),
        });
        services.AddSingleton(new PermissionDefinition(
            StoragePermissions.FileDelete,
            "Eliminar archivos",
            "Permite marcar archivos como eliminados.",
            "Storage",
            "high",
            RequiredModules: [])
        {
            Shape = new("storage.file", "Archivos", "delete"),
        });
        services.AddSingleton(new PermissionDefinition(
            StoragePermissions.FilePublish,
            "Publicar imágenes",
            "Permite publicar y despublicar imágenes y sus variantes.",
            "Storage",
            "high",
            RequiredModules: [])
        {
            Shape = new("storage.file", "Archivos", "publish"),
        });
        return services;
    }

    /// <summary>Las políticas de Storage: una por permiso, y las de lectura combinada que el módulo define. La otra mitad de cada permiso de `AddStorageModulePermissions`: sin la política, `RequireAuthorization` no resuelve y el síntoma es 500, no 403.</summary>
    internal static AuthorizationBuilder AddStorageModulePolicies(this AuthorizationBuilder authorization) =>
        authorization
            .AddPolicy(
                StoragePermissions.FileUpload,
                policy => AddPermissionRequirement(policy, StoragePermissions.FileUpload))
            .AddPolicy(
                StoragePermissions.FileRead,
                policy => AddPermissionRequirement(policy, StoragePermissions.FileRead))
            .AddPolicy(
                StoragePermissions.FileDelete,
                policy => AddPermissionRequirement(policy, StoragePermissions.FileDelete))
            .AddPolicy(
                StoragePermissions.FilePublish,
                policy => AddPermissionRequirement(policy, StoragePermissions.FilePublish));
}
