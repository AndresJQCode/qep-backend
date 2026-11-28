using Modules.Wms.Domain.Control;

namespace Modules.Wms.Application;

/// <summary>El número y el estado de una tarea, para nombrarla desde otra ficha.</summary>
public sealed record TaskRef(string Number, Modules.Wms.Domain.Tasks.WarehouseTaskStatus Status);

/// <summary>
/// Lo que la ficha de una novedad enlaza fuera de ella (BFF, spec 2026-11-28): la URL firmada de cada foto disponible y el número y
/// el estado del ajuste y del conteo de verificación. La pantalla muestra «ADJ-… · Aprobado» y la foto, y desde el servidor se
/// resuelve todo: el cliente no hace un viaje por enlace ni sabe firmar. Lo que no se encuentra queda en nulo (o sin entrada en
/// <see cref="EvidenceUrls"/>) y la ficha igual se compone.
/// </summary>
public sealed record IncidentReferences(
    string? AdjustmentNumber,
    string? AdjustmentStatus,
    string? VerificationTaskNumber,
    string? VerificationTaskStatus,
    IReadOnlyDictionary<Guid, string> EvidenceUrls);

/// <summary>Lee lo que <see cref="IncidentReferences"/> reúne: una lectura estrecha por cada cosa (sin cargar el ajuste ni la tarea) y,
/// para las fotos, una sola llamada a Storage por ficha. Todo con el tenant de la novedad.</summary>
public sealed class IncidentReferenceReader(
    IWarehouseTaskRepository tasks,
    IAdjustmentRepository adjustments,
    IWmsEvidenceLookup evidence)
{
    public async Task<IncidentReferences> ReadAsync(Incident incident, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(incident);

        var adjustment = incident.AdjustmentId is { } adjustmentId
            ? await adjustments.FindRefAsync(incident.TenantId, adjustmentId, cancellationToken)
            : null;
        TaskRef? count = null;
        if (incident.VerificationTaskId is { } countId)
        {
            (await tasks.FindRefsAsync(incident.TenantId, [countId], cancellationToken)).TryGetValue(countId, out count);
        }

        var fileIds = incident.Evidence.Select(value => value.FileId).Distinct().ToList();
        var urls = fileIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await evidence.ReadUrlsAsync(incident.TenantId, fileIds, cancellationToken);

        return new IncidentReferences(
            adjustment?.Number,
            adjustment?.Status.ToString(),
            count?.Number,
            count?.Status.ToString(),
            urls);
    }
}
