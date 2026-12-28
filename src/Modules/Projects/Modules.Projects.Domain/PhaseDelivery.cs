namespace Modules.Projects.Domain;

/// <summary>Entrega de fase (<c>PhaseDelivery</c>): la aceptación del cliente de una fase terminada (tarjeta 802). Deja cobrable su hito.
/// Vive en las columnas de su épica: hay una sola vigente por épica.</summary>
public sealed record PhaseDelivery(
    DateOnly AcceptedOn, string AcceptedByName, string? Note, Guid? RecordedByMemberId, DateTimeOffset RecordedAt)
{
    public const int AcceptedByNameMaxLength = 200;

    public const int NoteMaxLength = 2000;
}
