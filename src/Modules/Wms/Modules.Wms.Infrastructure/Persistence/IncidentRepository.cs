using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Infrastructure.Persistence;

internal sealed class IncidentRepository(WmsDbContext dbContext) : IIncidentRepository
{
    // Sólo lo que este build sabe materializar (KnownIncidentValues): un tipo o una resolución del corte siguiente no rompe la lista
    // ni los conteos mientras dura el despliegue.
    private static IQueryable<Incident> Known(IQueryable<Incident> query) =>
        query.Where(incident => KnownIncidentValues.Types.Contains(incident.Type)
            && (incident.Resolution == null || KnownIncidentValues.Resolutions.Contains(incident.Resolution.Value)));

    public void Add(Incident incident) => dbContext.Set<Incident>().Add(incident);

    public Task<Incident?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsSplitQuery()
            .Include(incident => incident.Evidence)
            .Include(incident => incident.Events)
            .FirstOrDefaultAsync(incident => incident.TenantId == tenantId && incident.Id == id, cancellationToken);

    public async Task<IncidentPage> ListAsync(
        Guid tenantId,
        Guid? warehouseId,
        IncidentStatus? status,
        IncidentType? type,
        Guid? inboundDocumentId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = Known(dbContext.Set<Incident>().AsNoTracking()).Where(incident => incident.TenantId == tenantId);
        if (inboundDocumentId is { } document)
        {
            query = query.Where(incident => incident.InboundDocumentId == document);
        }

        if (warehouseId is { } warehouse)
        {
            var id = new WarehouseId(warehouse);
            query = query.Where(incident => incident.WarehouseId == id);
        }

        if (status is { } wantedStatus)
        {
            query = query.Where(incident => incident.Status == wantedStatus);
        }

        if (type is { } wantedType)
        {
            query = query.Where(incident => incident.Type == wantedType);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(incident => incident.ReportedAt)
            .ThenByDescending(incident => incident.Number)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);
        return new IncidentPage(items, total);
    }

    public Task<int> CountOpenByInboundAsync(
        Guid tenantId, Guid inboundDocumentId, IReadOnlyCollection<IncidentType> types, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsNoTracking()
            .CountAsync(
                incident => incident.TenantId == tenantId
                    && incident.InboundDocumentId == inboundDocumentId
                    && types.Contains(incident.Type)
                    && (incident.Status == IncidentStatus.Open || incident.Status == IncidentStatus.InReview),
                cancellationToken);

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyCollection<Guid>>> ListOpenReceivingIdsByHandlingUnitAsync(
        Guid tenantId, IReadOnlyCollection<Guid> handlingUnitIds, CancellationToken cancellationToken)
    {
        if (handlingUnitIds.Count == 0)
        {
            return new Dictionary<Guid, IReadOnlyCollection<Guid>>();
        }

        var ids = handlingUnitIds.Distinct().ToArray();
        IncidentType[] receiving = [.. Enum.GetValues<IncidentType>().Where(IncidentCatalog.IsReceiving)];
        var rows = await dbContext.Set<Incident>()
            .AsNoTracking()
            .Where(incident => incident.TenantId == tenantId
                && incident.HandlingUnitId != null
                && ids.Contains(incident.HandlingUnitId.Value)
                && receiving.Contains(incident.Type)
                && (incident.Status == IncidentStatus.Open || incident.Status == IncidentStatus.InReview))
            .Select(incident => new { HandlingUnitId = incident.HandlingUnitId!.Value, incident.Id })
            .ToListAsync(cancellationToken);
        return rows
            .GroupBy(row => row.HandlingUnitId)
            .ToDictionary(group => group.Key, group => (IReadOnlyCollection<Guid>)[.. group.Select(row => row.Id)]);
    }

    public Task<int> CountOpenAsync(Guid tenantId, Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = new WarehouseId(warehouseId);
        return Known(dbContext.Set<Incident>().AsNoTracking())
            .CountAsync(
                incident => incident.TenantId == tenantId
                    && incident.WarehouseId == id
                    && (incident.Status == IncidentStatus.Open || incident.Status == IncidentStatus.InReview),
                cancellationToken);
    }

    public Task<Incident?> GetWithEventsAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(incident => incident.Evidence)
            .Include(incident => incident.Events)
            .FirstOrDefaultAsync(incident => incident.TenantId == tenantId && incident.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Incident>> ListBySourceTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        await Known(dbContext.Set<Incident>().AsNoTracking())
            .Where(incident => incident.TenantId == tenantId && incident.SourceTaskId == taskId)
            .OrderBy(incident => incident.ReportedAt)
            .ThenBy(incident => incident.Number)
            .ToListAsync(cancellationToken);

    public Task<bool> ExistsWithOperationKeyAsync(Guid tenantId, string operationKey, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsNoTracking()
            .AnyAsync(incident => incident.TenantId == tenantId && incident.OperationKey == operationKey, cancellationToken);

    public async Task<IReadOnlyList<Incident>> ListOpenVerifiedByAsync(
        Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
        await Known(dbContext.Set<Incident>())
            .AsSplitQuery()
            .Include(incident => incident.Evidence)
            .Include(incident => incident.Events)
            .Where(incident => incident.TenantId == tenantId
                && incident.VerificationTaskId == countTaskId
                && (incident.Status == IncidentStatus.Open || incident.Status == IncidentStatus.InReview))
            .OrderBy(incident => incident.ReportedAt)
            .ThenBy(incident => incident.Number)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Incident>> ListVerifiedByAsync(
        Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
        await Known(dbContext.Set<Incident>())
            .AsSplitQuery()
            .Include(incident => incident.Evidence)
            .Include(incident => incident.Events)
            .Where(incident => incident.TenantId == tenantId && incident.VerificationTaskId == countTaskId)
            .OrderBy(incident => incident.ReportedAt)
            .ThenBy(incident => incident.Number)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Incident>> ListRecountedByAsync(
        Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
        await dbContext.Set<Incident>()
            .Where(incident => incident.TenantId == tenantId && incident.RecountTaskId == countTaskId)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<CountTrace>> ListTracesOfRecountAsync(
        Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
        await TracesAsync(
            tenantId,
            dbContext.Set<Incident>().Where(incident => incident.TenantId == tenantId && incident.RecountTaskId == countTaskId),
            cancellationToken);

    public async Task<IReadOnlyList<CountTrace>> ListTracesOfKeyAsync(
        Guid tenantId, StockKey key, IReadOnlyCollection<StockStatus> statuses, CancellationToken cancellationToken)
    {
        var owner = new OwnerId(key.OwnerId);
        var location = new LocationId(key.LocationId);
        LotId? lot = key.LotId is { } lotId ? new LotId(lotId) : null;
        var anyUnstated = statuses.Contains(StockStatus.Available);
        StockStatus[] counted = [.. statuses];
        var query = dbContext.Set<Incident>().Where(incident => incident.TenantId == tenantId
            && incident.LocationId == location
            && incident.VariantId == key.VariantId
            && incident.OwnerId == owner
            && (incident.StockStatus == null ? anyUnstated : counted.Contains(incident.StockStatus.Value)));
        if (lot is not null)
        {
            query = query.Where(incident => incident.LotId == null || incident.LotId == lot);
        }

        return await TracesAsync(tenantId, query, cancellationToken);
    }

    private async Task<IReadOnlyList<CountTrace>> TracesAsync(
        Guid tenantId, IQueryable<Incident> query, CancellationToken cancellationToken) =>
        await query
            .AsNoTracking()
            .Select(incident => new CountTrace(
                incident.ReportedBy,
                incident.AdjustmentId,
                incident.SourceTaskId,
                incident.RecountTaskId != null,
                dbContext.Set<Modules.Wms.Domain.Tasks.WarehouseTask>().Any(task => task.TenantId == tenantId
                    && task.Id == incident.RecountTaskId
                    && task.Status == Modules.Wms.Domain.Tasks.WarehouseTaskStatus.Cancelled)))
            .ToListAsync(cancellationToken);

    public Task<Incident?> FindByFollowUpTaskAsync(Guid tenantId, Guid taskId, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsSplitQuery()
            .Include(incident => incident.Evidence)
            .Include(incident => incident.Events)
            .FirstOrDefaultAsync(incident => incident.TenantId == tenantId && incident.FollowUpTaskId == taskId, cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListOpenWrongItemsOfOrderAsync(
        Guid tenantId, Guid outboundOrderId, CancellationToken cancellationToken) =>
        await dbContext.Set<Incident>()
            .AsNoTracking()
            .Where(incident => incident.TenantId == tenantId
                && incident.Type == IncidentType.WrongItemPicked
                && (incident.Status == IncidentStatus.Open || incident.Status == IncidentStatus.InReview)
                && dbContext.Set<Modules.Wms.Domain.Tasks.WarehouseTask>().Any(task => task.TenantId == tenantId
                    && task.Id == incident.SourceTaskId
                    && task.SourceType == Modules.Wms.Domain.Tasks.TaskSourceType.OutboundOrder
                    && task.SourceId == outboundOrderId))
            .OrderBy(incident => incident.ReportedAt)
            .Select(incident => incident.Id)
            .ToListAsync(cancellationToken);

    public Task<Incident?> FindByAdjustmentAsync(Guid tenantId, Guid adjustmentId, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsSplitQuery()
            .Include(incident => incident.Evidence)
            .Include(incident => incident.Events)
            .FirstOrDefaultAsync(
                incident => incident.TenantId == tenantId && incident.AdjustmentId == adjustmentId, cancellationToken);

    public async Task<IReadOnlyList<OpenCountVariance>> ListOpenCountVariancesAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        var ids = variantIds.ToArray();
        var rows = await (
                from incident in dbContext.Set<Incident>().AsNoTracking()
                join adjustment in dbContext.Set<Adjustment>().AsNoTracking()
                    on incident.AdjustmentId equals (Guid?)adjustment.Id
                where incident.TenantId == tenantId
                    && adjustment.TenantId == tenantId
                    && incident.Type == IncidentType.CountVariance
                    && (incident.Status == IncidentStatus.Open || incident.Status == IncidentStatus.InReview)
                    && incident.VariantId != null
                    && ids.Contains(incident.VariantId.Value)
                orderby adjustment.Number
                select new
                {
                    incident.OwnerId,
                    incident.LocationId,
                    incident.VariantId,
                    incident.LotId,
                    incident.StockStatus,
                    incident.ExpectedQty,
                    incident.ActualQty,
                    AdjustmentId = adjustment.Id,
                    adjustment.Number,
                    adjustment.OccurredAt,
                })
            .ToListAsync(cancellationToken);

        return
        [
            .. rows
                .Where(row => row is { LocationId: not null, StockStatus: not null, ExpectedQty: not null, ActualQty: not null })
                .Select(row => new OpenCountVariance(
                    new StockKey(
                        row.OwnerId.Value, row.LocationId!.Value.Value, row.VariantId!.Value, row.LotId?.Value, row.StockStatus!.Value),
                    row.ExpectedQty!.Value,
                    row.ActualQty!.Value,
                    row.AdjustmentId,
                    row.Number,
                    row.OccurredAt)),
        ];
    }

    public async Task<IReadOnlyList<Guid>> ListReportersVerifiedByAsync(
        Guid tenantId, Guid countTaskId, CancellationToken cancellationToken) =>
        await dbContext.Set<Incident>()
            .AsNoTracking()
            .Where(incident => incident.TenantId == tenantId && incident.VerificationTaskId == countTaskId)
            .Select(incident => incident.ReportedBy)
            .Distinct()
            .ToListAsync(cancellationToken);

    public Task<bool> HasReportedVerifiedByAsync(
        Guid tenantId, Guid countTaskId, Guid memberId, CancellationToken cancellationToken) =>
        dbContext.Set<Incident>()
            .AsNoTracking()
            .AnyAsync(
                incident => incident.TenantId == tenantId
                    && incident.VerificationTaskId == countTaskId
                    && incident.ReportedBy == memberId,
                cancellationToken);

    public async Task<IReadOnlyList<Guid>> ListFullLocationsOfLineAsync(
        Guid tenantId, Guid taskLineId, CancellationToken cancellationToken) =>
        await dbContext.Set<Incident>()
            .AsNoTracking()
            .Where(incident => incident.TenantId == tenantId
                && incident.Type == IncidentType.LocationFull
                && incident.SourceTaskLineId == taskLineId
                && incident.LocationId != null)
            .Select(incident => incident.LocationId!.Value.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

    // Como la numeración de ajustes y de tareas: el lock bloqueante va antes del conteo y vive hasta que la transacción confirme, así
    // dos reportes simultáneos numeran en serie. El índice único del número queda como último recurso.
    public async Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken) =>
        (await NextNumbersAsync(tenantId, today, 1, cancellationToken))[0];

    public async Task<IReadOnlyList<string>> NextNumbersAsync(
        Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("NextNumbersAsync requires the transaction from BeginTransactionAsync.");
        }

        var lockKey = "incident-seq:" + tenantId.ToString("D");
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock({WmsUnitOfWork.WmsLockNamespace}, hashtext({lockKey}))", cancellationToken);

        var prefix = "NOV-" + today.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "-";
        var pattern = prefix + "%";
        var existing = await dbContext.Database
            .SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM wms.incidents WHERE tenant_id = {tenantId} AND number LIKE {pattern}")
            .ToListAsync(cancellationToken);
        // count + 1 sólo es único mientras nunca se borre una novedad (hoy ninguna ruta las borra): con un borrado, el conteo bajaría y el
        // número repetiría uno ya usado, y sólo el índice único del número lo frenaría.
        var first = existing.Single() + 1;
        return [.. Enumerable.Range(0, count).Select(offset => prefix + (first + offset).ToString("D4", CultureInfo.InvariantCulture))];
    }
}
