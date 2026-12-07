using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

// Spec 2026-12-07 (reubicación asistida por IA) §7.5 y §9. El puerto hacia la IA vive en WarehouseAiPorts.cs; aquí, el registro.

/// <summary>Dónde quedó una página del registro: la última fila mostrada.</summary>
public sealed record IntelligenceAiCursor(DateTimeOffset CreatedAt, Guid Id);

public interface IIntelligenceAiRequestRepository
{
    void Add(IntelligenceAiRequest request);

    /// <summary><paramref name="tracked"/> sólo para completarla; las lecturas van sin rastreo.</summary>
    Task<IntelligenceAiRequest?> FindAsync(
        Guid tenantId, Guid warehouseId, Guid id, bool tracked, CancellationToken cancellationToken);

    /// <summary>Los instantes de las consultas del miembro después de <paramref name="since"/>, de cualquier bodega y tipo: lo que
    /// cuenta el tope.</summary>
    Task<IReadOnlyList<DateTimeOffset>> ListMemberTimesAsync(
        Guid tenantId, Guid memberId, DateTimeOffset since, CancellationToken cancellationToken);

    /// <summary>Del más reciente al más viejo, desde después de <paramref name="after"/>.</summary>
    Task<IReadOnlyList<IntelligenceAiRequest>> ListAsync(
        Guid tenantId, Guid warehouseId, IntelligenceAiCursor? after, int take, CancellationToken cancellationToken);
}

/// <summary>El recurso y la acción de auditoría de una llamada de IA. Sólo metadatos: ni la pregunta ni la respuesta.</summary>
public static class IntelligenceAiAudit
{
    public const string Resource = "wms.intelligence_ai_request";
    public const string Called = "wms.intelligence.ai_called";
}
