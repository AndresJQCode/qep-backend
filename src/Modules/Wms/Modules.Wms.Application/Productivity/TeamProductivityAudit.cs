using System.Globalization;
using Modules.Tenancy.Application;

namespace Modules.Wms.Application;

/// <summary>Quién vio qué (spec de productividad del supervisor §8.2): la clave con la que una consulta se audita una sola vez por día.</summary>
public sealed record ProductivityView(
    Guid TenantId, Guid ActorId, string ResourceType, string ResourceId, Guid WarehouseId, DateOnly From, DateOnly To)
{
    internal const string WarehouseField = "warehouseId";
    internal const string FromField = "from";
    internal const string ToField = "to";

    /// <summary>La parte de la clave que vive en <c>changed_fields</c>. La misma que se escribe y por la que se pregunta: sin <c>period</c>, porque
    /// «hoy» y un rango de hoy a hoy son la misma consulta.</summary>
    public IReadOnlyDictionary<string, string?> KeyFields => new Dictionary<string, string?>
    {
        [WarehouseField] = WarehouseId.ToString(),
        [FromField] = From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        [ToField] = To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };
}

/// <summary>Lo que el WMS lee de la auditoría que él mismo escribe, para no repetir la misma vista (precedente: <c>IAutomationsAuditQueries</c>).</summary>
public interface IWmsProductivityAuditQueries
{
    /// <summary>Si ya hay una entrada <c>wms.productivity.viewed</c> con esa clave desde <paramref name="since"/>. Se acota por tiempo: el único
    /// índice útil de <c>audit.entries</c> es <c>(tenant_id, occurred_at)</c>.</summary>
    Task<bool> HasViewedSinceAsync(ProductivityView view, DateTimeOffset since, CancellationToken cancellationToken);
}

/// <summary>
/// §8.2 (D-2): deja la fila de la consulta <b>antes</b> de que el handler responda; si no se puede escribir, la petición falla y no salen datos. Una
/// vez por día local (zona de la bodega) para la misma clave. Es la segunda excepción a «un GET no escribe» del módulo (la primera es
/// <see cref="IWmsProvisioner"/>). Dos peticiones simultáneas pueden dejar dos filas: inofensivo, sin candado ni índice único.
/// </summary>
public sealed class TeamProductivityAudit(
    IExecutionContext executionContext, IWmsProductivityAuditQueries queries, IWmsAuditRecorder audit, IWmsUnitOfWork unitOfWork)
{
    /// <summary>El resumen: el recurso es la bodega («vio a todo el equipo en ese período»; no se lista a cada persona).</summary>
    public Task RecordWarehouseAsync(Guid tenantId, Guid warehouseId, TeamProductivityReading reading, CancellationToken cancellationToken) =>
        RecordAsync(tenantId, WmsAuditActions.Resources.Warehouse, warehouseId, warehouseId, reading, cancellationToken);

    /// <summary>El detalle: el recurso es la persona consultada.</summary>
    public Task RecordOperatorAsync(
        Guid tenantId, Guid warehouseId, Guid memberId, TeamProductivityReading reading, CancellationToken cancellationToken) =>
        RecordAsync(tenantId, WmsAuditActions.Resources.OperatorProductivity, memberId, warehouseId, reading, cancellationToken);

    private async Task RecordAsync(
        Guid tenantId, string resourceType, Guid resourceId, Guid warehouseId, TeamProductivityReading reading, CancellationToken cancellationToken)
    {
        var view = new ProductivityView(
            tenantId, executionContext.SubjectId, resourceType, resourceId.ToString(), warehouseId, reading.Period.From, reading.Period.To);
        var calendar = new TenantCalendar(reading.Now, reading.Zone);
        if (await queries.HasViewedSinceAsync(view, calendar.StartOfDayUtc(calendar.Today), cancellationToken))
        {
            return;
        }

        audit.Record(
            tenantId,
            view.ActorId,
            WmsActorType.Human,
            WmsAuditActions.ProductivityViewed,
            view.ResourceType,
            view.ResourceId,
            new Dictionary<string, string?>(view.KeyFields) { ["period"] = reading.Period.Period.ToString() },
            reading.Now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
