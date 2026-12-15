using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record ListProjectCommentsQuery(Guid TenantId, Guid QuotationId)
    : IQuery<IReadOnlyList<ProjectQuotationCommentDto>>;

public sealed record AddProjectCommentCommand(Guid TenantId, Guid QuotationId, AddProjectCommentRequest Request)
    : ICommand<ProjectQuotationCommentDto>;

/// <summary>El hilo de comentarios de una cotización de proyecto con plan (spec 2026-12-15 §2): del más nuevo al más viejo, sin paginar.
/// Lo lee quien tiene <c>projects.read</c>; una cotización sin plan es 404.</summary>
public sealed class ListProjectCommentsHandler(
    IQuotationRepository repository,
    IProjectQuotationCommentRepository comments,
    IQuotationAdvisorLookup advisorLookup,
    IExecutionContext executionContext,
    ITenantModules tenantModules)
    : IQueryHandler<ListProjectCommentsQuery, IReadOnlyList<ProjectQuotationCommentDto>>
{
    public async Task<IReadOnlyList<ProjectQuotationCommentDto>> HandleAsync(
        ListProjectCommentsQuery query, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, query.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, query.TenantId, query.QuotationId, cancellationToken);
        var listed = await comments.ListAsync(query.TenantId, quotation.Id, cancellationToken);
        return await ProjectQuotationCommentDtos.ComposeAsync(advisorLookup, query.TenantId, listed, cancellationToken);
    }
}

/// <summary>
/// Comentar (spec 2026-12-15 §2, D-14): lo hace quien tiene <c>projects.read</c>, en cualquier estado de la cotización. Orden: acceso
/// → validador → la cotización (404 si no es de plan) → el autor (la membresía de quien llama) → cada archivo tiene que estar
/// disponible bajo el dueño de esta cotización (<c>422 comment_file_invalid</c> en el <c>FileIds[i]</c> que sobra: el de otra
/// cotización, uno pendiente, rechazado o inexistente responden igual) → comentario y auditoría en la misma transacción. Un archivo que
/// ya está en otro comentario pasa acá y pierde en <c>IX_project_quotation_comment_files_file</c> al guardar, con el mismo código
/// (<c>QuotationsUnitOfWork</c>). El comentario no pasa por el agregado: no sube la versión de la cotización, así que no choca con el
/// estimador que guarda el alcance.
/// </summary>
public sealed class AddProjectCommentHandler(
    IQuotationRepository repository,
    IProjectQuotationCommentRepository comments,
    IProjectCommentAttachmentStorage storage,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationAdvisorLookup advisorLookup,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantModules tenantModules,
    IValidator<AddProjectCommentRequest> validator)
    : ICommandHandler<AddProjectCommentCommand, ProjectQuotationCommentDto>
{
    public async Task<ProjectQuotationCommentDto> HandleAsync(
        AddProjectCommentCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureReaderAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command.Request, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        var author = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);

        var files = await ResolveFilesAsync(
            command.TenantId, quotation.Id, command.Request.FileIds ?? [], cancellationToken);
        var now = clock.UtcNow;
        var comment = ProjectQuotationComment.Create(
            Guid.CreateVersion7(), command.TenantId, quotation.Id, author.Value, command.Request.Text!, files, now);
        comments.Add(comment);
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.comment_added",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return (await ProjectQuotationCommentDtos.ComposeAsync(
            advisorLookup, command.TenantId, [comment], cancellationToken))[0];
    }

    // Cada archivo se pregunta a Storage con el par (empresa, cotización): el dueño del archivo es la cotización, así que el de otra
    // no aparece. Se juntan todos los que fallan para que la pantalla marque cada chip.
    private async Task<IReadOnlyList<ProjectQuotationCommentFile>> ResolveFilesAsync(
        Guid tenantId, QuotationId quotationId, IReadOnlyList<Guid> fileIds, CancellationToken cancellationToken)
    {
        var files = new List<ProjectQuotationCommentFile>(fileIds.Count);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        for (var index = 0; index < fileIds.Count; index++)
        {
            var file = await storage.FindAvailableAsync(tenantId, quotationId.Value, fileIds[index], cancellationToken);
            if (file is null)
            {
                errors[$"FileIds[{index}]"] = ["Este archivo no está disponible para esta cotización: súbelo de nuevo."];
                continue;
            }

            files.Add(new ProjectQuotationCommentFile(file.FileId, file.Name, file.MimeType, file.SizeBytes));
        }

        if (errors.Count > 0)
        {
            throw new QuotationsDomainException(
                ProjectErrors.CommentFileInvalid, "Un archivo del comentario no es válido para esta cotización.", errors);
        }

        return files;
    }
}

/// <summary>Arma los comentarios como los pinta el hilo, nombrando una sola vez a cada autor (una llamada para toda la lista).</summary>
internal static class ProjectQuotationCommentDtos
{
    public static async Task<IReadOnlyList<ProjectQuotationCommentDto>> ComposeAsync(
        IQuotationAdvisorLookup advisorLookup,
        Guid tenantId,
        IReadOnlyList<ProjectQuotationComment> comments,
        CancellationToken cancellationToken)
    {
        if (comments.Count == 0)
        {
            return [];
        }

        var authors = await advisorLookup.FindAsync(
            tenantId, [.. comments.Select(comment => comment.AuthorMemberId).Distinct()], cancellationToken);
        return
        [
            .. comments.Select(comment => new ProjectQuotationCommentDto(
                comment.Id,
                comment.AuthorMemberId,
                authors.GetValueOrDefault(comment.AuthorMemberId)?.Label,
                comment.Text,
                comment.CreatedAt,
                [.. comment.Files.Select(file => new ProjectQuotationCommentFileDto(
                    file.FileId, file.FileName, file.MimeType, file.SizeBytes))])),
        ];
    }
}
