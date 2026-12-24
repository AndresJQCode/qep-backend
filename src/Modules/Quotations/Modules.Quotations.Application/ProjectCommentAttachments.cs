using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record OpenProjectCommentAttachmentCommand(
    Guid TenantId, Guid QuotationId, ProjectCommentAttachmentRequest Request)
    : ICommand<ProjectCommentAttachmentSessionDto>;

public sealed record CompleteProjectCommentAttachmentCommand(Guid TenantId, Guid QuotationId, Guid FileId)
    : ICommand<ProjectCommentAttachmentStatusDto>;

public sealed record GetProjectCommentFileDownloadQuery(Guid TenantId, Guid QuotationId, Guid FileId)
    : IQuery<ProjectCommentDownloadDto>;

internal static class ProjectCommentFiles
{
    /// <summary>El archivo de un comentario que no es de esta cotización, no está disponible o no se subió: todos responden lo mismo
    /// (<c>422 comment_file_invalid</c>), para que el código no diga de quién es un id que no es de esta cotización.</summary>
    public static QuotationsDomainException Invalid() =>
        new(ProjectErrors.CommentFileInvalid, "El archivo no está disponible para esta cotización: súbelo de nuevo.");

    public static ResourceNotFoundException NotFound(Guid fileId) =>
        new(ProjectErrors.CommentFileNotFound, $"File '{fileId}' was not found in the comments of this quotation.");
}

/// <summary>
/// Abrir la subida de un adjunto de comentario (spec 2026-12-15 §2, D-14). Orden: acceso → validador (nombre, tipo y tamaño, cada uno
/// en su campo) → la cotización (404 si no es de plan) → Storage con el dueño de esta cotización. Se puede abrir en cualquier estado:
/// comentar también.
/// </summary>
public sealed class OpenProjectCommentAttachmentHandler(
    IQuotationRepository repository,
    IProjectCommentAttachmentStorage storage,
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IValidator<ProjectCommentAttachmentRequest> validator)
    : ICommandHandler<OpenProjectCommentAttachmentCommand, ProjectCommentAttachmentSessionDto>
{
    public async Task<ProjectCommentAttachmentSessionDto> HandleAsync(
        OpenProjectCommentAttachmentCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        var upload = await storage.OpenAsync(
            command.TenantId,
            quotation.Id.Value,
            command.Request.Name!.Trim(),
            ProjectCommentAttachmentRules.NormalizeMimeType(command.Request.MimeType!),
            command.Request.SizeBytes!.Value,
            cancellationToken);
        // AbsoluteUri y no ToString(): ToString() desescapa la URL firmada (.claude/rules/storage-r2.md).
        return new ProjectCommentAttachmentSessionDto(upload.FileId, upload.UploadUrl.AbsoluteUri, upload.Headers);
    }
}

/// <summary>
/// Completar la subida (D-14): Storage corre el mismo pipeline de siempre (tamaño, magic bytes, antivirus, promoción) con el dueño de
/// esta cotización. Un archivo de otra cotización, uno que no existe y uno cuyo PUT todavía no llegó responden lo mismo: <c>422
/// comment_file_invalid</c> (sin un 428 nuevo). Uno cuyo contenido no pasó es <c>rejected</c>, no un error: la pantalla lo dice antes
/// de enviar el comentario.
/// </summary>
public sealed class CompleteProjectCommentAttachmentHandler(
    IQuotationRepository repository,
    IProjectCommentAttachmentStorage storage,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : ICommandHandler<CompleteProjectCommentAttachmentCommand, ProjectCommentAttachmentStatusDto>
{
    public async Task<ProjectCommentAttachmentStatusDto> HandleAsync(
        CompleteProjectCommentAttachmentCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        return await storage.CompleteAsync(command.TenantId, quotation.Id.Value, command.FileId, cancellationToken) switch
        {
            ProjectCommentAttachmentCompletion.Available => new ProjectCommentAttachmentStatusDto("available"),
            ProjectCommentAttachmentCompletion.Rejected => new ProjectCommentAttachmentStatusDto("rejected"),
            _ => throw ProjectCommentFiles.Invalid(),
        };
    }
}

/// <summary>
/// Descargar un archivo de un comentario (D-14, D-15): lo lee quien tiene <c>projects.read</c>, revalidado acá (otra empresa es 403).
/// Sólo se baja un archivo que un comentario de esta cotización nombra: uno subido y nunca adjuntado, uno de otra cotización y uno que
/// no existe son el mismo <c>404 comment_file_not_found</c>. La URL la firma Storage por 5 minutos, y antes comprueba que el archivo
/// sea de esta cotización y esté disponible.
/// </summary>
public sealed class GetProjectCommentFileDownloadHandler(
    IQuotationRepository repository,
    IProjectQuotationCommentRepository comments,
    IProjectCommentAttachmentStorage storage,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<GetProjectCommentFileDownloadQuery, ProjectCommentDownloadDto>
{
    public async Task<ProjectCommentDownloadDto> HandleAsync(
        GetProjectCommentFileDownloadQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);
        if (!await comments.HasFileAsync(query.TenantId, quotation.Id, query.FileId, cancellationToken))
        {
            throw ProjectCommentFiles.NotFound(query.FileId);
        }

        var url = await storage.CreateDownloadUrlAsync(query.TenantId, quotation.Id.Value, query.FileId, cancellationToken)
            ?? throw ProjectCommentFiles.NotFound(query.FileId);
        // AbsoluteUri y no ToString(): ToString() desescapa la URL firmada (.claude/rules/storage-r2.md).
        return new ProjectCommentDownloadDto(url.AbsoluteUri);
    }
}
