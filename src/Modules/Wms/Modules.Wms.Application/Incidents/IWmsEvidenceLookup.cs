namespace Modules.Wms.Application;

/// <summary>Wms → Storage (spec 2026-11-26 §8.4, DA-49): cuáles de los archivos que una novedad nombra son evidencia del tenant. Wms
/// no referencia Storage; el composition root lo adapta.</summary>
public interface IWmsEvidenceLookup
{
    /// <summary>Los ids que son archivos <c>WmsEvidence</c> del tenant, en cualquier estado (pueden estar subiendo todavía, DA-49). Los
    /// de otro tenant o de otro tipo de dueño no vienen, como uno que no existe.</summary>
    Task<IReadOnlySet<Guid>> FindEvidenceAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);

    /// <summary>La URL firmada de lectura (<c>fileId → url</c>) de los archivos <c>WmsEvidence</c> del tenant que ya están disponibles,
    /// en una sola llamada. La foto que todavía sube, la que ya no existe y la de otro tenant no vienen: la pantalla las pinta sin
    /// imagen en vez de romper la ficha. La URL vence pronto (la vida por defecto de Storage), así que cada lectura de la ficha firma de nuevo.</summary>
    Task<IReadOnlyDictionary<Guid, string>> ReadUrlsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken);
}
