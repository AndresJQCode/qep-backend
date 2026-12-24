namespace Modules.Quotations.Domain;

/// <summary>
/// Un comentario del hilo de una cotización de proyecto con plan (spec 2026-12-15 §2, D-14): lo que se dicen el líder y el estimador
/// mientras se estima y se pone precio, con archivos de apoyo. No es parte del agregado <see cref="Quotation"/>: comentar no sube su
/// versión, así que un estimador que guarda el alcance no choca (412) con quien comenta. Sólo se inserta: ni se edita ni se borra
/// (calco de <c>SupportTicketNote</c>). Se escribe en cualquier estado de la cotización, anulada incluida.
/// </summary>
public sealed class ProjectQuotationComment
{
    private readonly List<ProjectQuotationCommentFile> _files = [];

    // EF Core materializa por acá; Create es la única entrada para el código.
    private ProjectQuotationComment()
    {
        Text = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public QuotationId QuotationId { get; private set; }

    public Guid AuthorMemberId { get; private set; }

    public string Text { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>En el orden en que se mandaron (por <see cref="ProjectQuotationCommentFile.Position"/>).</summary>
    public IReadOnlyList<ProjectQuotationCommentFile> Files => [.. _files.OrderBy(file => file.Position)];

    /// <summary>
    /// Red del dominio: el texto de 1 a <see cref="ProjectPlanLimits.CommentTextMaxLength"/> tras recortar (se guarda recortado) y a lo
    /// sumo <see cref="ProjectPlanLimits.CommentMaxFiles"/> archivos, sin repetir. El validador de la API da el campo primero; esta guarda
    /// deja al dominio independiente de quien lo llame. El id lo genera quien llama (<c>Guid.CreateVersion7()</c>).
    /// </summary>
    public static ProjectQuotationComment Create(
        Guid id,
        Guid tenantId,
        QuotationId quotationId,
        Guid authorMemberId,
        string text,
        IReadOnlyList<ProjectQuotationCommentFile> files,
        DateTimeOffset now)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A comment needs its id.", nameof(id));
        }

        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > ProjectPlanLimits.CommentTextMaxLength)
        {
            throw new ArgumentException(
                $"The comment text must have between 1 and {ProjectPlanLimits.CommentTextMaxLength} characters.", nameof(text));
        }

        ArgumentNullException.ThrowIfNull(files);
        if (files.Count > ProjectPlanLimits.CommentMaxFiles || files.Select(file => file.FileId).Distinct().Count() != files.Count)
        {
            throw new ArgumentException(
                $"A comment takes up to {ProjectPlanLimits.CommentMaxFiles} different files.", nameof(files));
        }

        var comment = new ProjectQuotationComment
        {
            Id = id,
            TenantId = tenantId,
            QuotationId = quotationId,
            AuthorMemberId = authorMemberId,
            Text = trimmed,
            CreatedAt = now,
        };
        for (var position = 0; position < files.Count; position++)
        {
            comment._files.Add(files[position].At(id, position));
        }

        return comment;
    }
}

/// <summary>
/// Un archivo de un comentario, con la foto de su nombre, su tipo y su tamaño tal como Storage los verificó: el comentario los pinta
/// sin pedir el archivo a Storage. <see cref="FileId"/> es una referencia blanda a <c>storage.file_resources</c> (otro esquema, sin FK).
/// </summary>
public sealed class ProjectQuotationCommentFile
{
    // EF Core materializa por acá.
    private ProjectQuotationCommentFile()
    {
        FileName = string.Empty;
        MimeType = string.Empty;
    }

    public ProjectQuotationCommentFile(Guid fileId, string fileName, string mimeType, long sizeBytes)
    {
        FileId = fileId;
        FileName = fileName;
        MimeType = mimeType;
        SizeBytes = sizeBytes;
    }

    public Guid CommentId { get; private set; }

    public Guid FileId { get; private set; }

    public int Position { get; private set; }

    public string FileName { get; private set; }

    public string MimeType { get; private set; }

    public long SizeBytes { get; private set; }

    /// <summary>La misma foto ya puesta en un comentario y en su lugar.</summary>
    internal ProjectQuotationCommentFile At(Guid commentId, int position) =>
        new(FileId, FileName, MimeType, SizeBytes) { CommentId = commentId, Position = position };
}
