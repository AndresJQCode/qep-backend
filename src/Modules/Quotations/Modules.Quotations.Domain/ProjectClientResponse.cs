namespace Modules.Quotations.Domain;

/// <summary>Qué contestó el cliente desde el enlace de aprobación sin aprobar (spec 792). Viaja por nombre.</summary>
public enum ProjectClientAnswer
{
    ChangesRequested,
    Rejected
}

/// <summary>
/// La respuesta del cliente (spec 792): qué contestó, el texto (plano, tal cual lo escribió, sin los espacios de los extremos),
/// cuándo y por cuál enlace. Se guarda en la columna <c>project_client_response</c> de la cotización; la vigente la decide
/// <see cref="Quotation.ActiveProjectClientResponse"/>.
/// </summary>
public sealed record ProjectClientResponse(ProjectClientAnswer Answer, string? Comment, DateTimeOffset At, Guid LinkId)
{
    public const int CommentMaxLength = 2000;
}
