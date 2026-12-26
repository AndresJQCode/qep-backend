namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>Una fila por cierre ya avisado de que el plazo de soporte está por vencer (tarjeta 806). Sólo la escribe
/// <c>ProjectSupportNoticeMarks</c> por SQL; la clase existe para que la migración cree la tabla y para preguntar qué cierres ya se avisaron.
/// <see cref="ClosingId"/> es el <c>Id</c> de la fila <c>Closed</c> de <c>project_status_changes</c>.</summary>
internal sealed class ProjectSupportNoticeMark
{
    public Guid ClosingId { get; set; }

    public Guid TenantId { get; set; }

    public Guid ProjectId { get; set; }

    public DateTimeOffset NotifiedAt { get; set; }
}
