namespace Modules.Projects.Domain;

/// <summary>
/// La exigencia del anticipo quitada en un proyecto, con su motivo (spec 2026-12-22, tarjeta 638). Vive fuera del agregado
/// <see cref="Project"/>, como <see cref="ProjectCharge"/>: escribirla no sube la versión del proyecto, o quien cobra chocaría con quien
/// mueve historias. Hay a lo sumo una por proyecto (su llave es el proyecto) y vale para siempre: no hay ruta para volver a poner la
/// exigencia. El motivo se guarda aquí y no viaja a la auditoría, que sólo lleva nombres de campos.
/// </summary>
public sealed class ProjectAdvanceWaiver
{
    /// <summary>El mismo tope que el motivo de un cobro: el validador (<c>ChargeReason</c>) mide con el de <see cref="ProjectCharge"/>, y una sola constante
    /// evita que un motivo pase el validador y rompa en <see cref="Create"/> con un 500 en vez de dar el 422.</summary>
    public const int ReasonMaxLength = ProjectCharge.ReasonMaxLength;

    private ProjectAdvanceWaiver()
    {
    }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>El motivo, recortado: de 1 a <see cref="ReasonMaxLength"/> caracteres. El validador de Application da el 422 con campo.</summary>
    public string Reason { get; private set; } = string.Empty;

    public DateTimeOffset WaivedAt { get; private set; }

    public static ProjectAdvanceWaiver Create(Guid tenantId, Guid projectId, string reason, DateTimeOffset now)
    {
        var trimmed = reason?.Trim();
        ArgumentException.ThrowIfNullOrEmpty(trimmed, nameof(reason));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(trimmed.Length, ReasonMaxLength, nameof(reason));
        return new ProjectAdvanceWaiver { TenantId = tenantId, ProjectId = projectId, Reason = trimmed, WaivedAt = now };
    }
}
