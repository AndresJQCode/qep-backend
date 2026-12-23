namespace Modules.Catalog.Infrastructure.Persistence;

/// <summary>
/// La marca de un tenant al que ya se le sembró «Lista base» (spec 2026-12-22, tarjeta 596).
/// </summary>
/// <remarks>
/// Es sólo persistencia: con la fila el arranque no vuelve a crear la lista, así una lista borrada a propósito no revive.
/// </remarks>
internal sealed class BasePriceListSeed
{
    public Guid TenantId { get; init; }

    public DateTimeOffset SeededAt { get; init; }
}
