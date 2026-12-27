namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>La ventana del aviso de un cierre (tarjeta 848): entre qué fechas puede avisar que su plazo de soporte está por vencer. Es sólo el
/// filtro del barrido: no es la fuente de <c>endsOn</c> ni significa «avisado». Una fila por cierre, que se inserta una vez y no se actualiza;
/// sólo la escribe <c>ProjectSupportNoticeWindowStore</c> por SQL. <see cref="ClosingId"/> es el <c>Id</c> de la fila <c>Closed</c> de
/// <c>project_status_changes</c>.</summary>
internal sealed class ProjectSupportNoticeWindowRow
{
    public Guid ClosingId { get; set; }

    public Guid TenantId { get; set; }

    public Guid ProjectId { get; set; }

    /// <summary><c>null</c>, igual que <see cref="NotifyUntil"/>, si el cierre no tiene plazo de soporte.</summary>
    public DateOnly? NotifyFrom { get; set; }

    public DateOnly? NotifyUntil { get; set; }

    public DateTimeOffset RecordedAt { get; set; }
}
