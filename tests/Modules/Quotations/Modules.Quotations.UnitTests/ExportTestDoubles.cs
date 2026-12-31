using BuildingBlocks.Application;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

// Dobles de la exportación asíncrona. Como el resto del repositorio, a mano y sin librería de
// mocking: registran lo que reciben para que la prueba afirme qué salió hacia cada puerto.

/// <summary>La cola sin Postgres: toma con <see cref="ExportJob.Claim"/>, que es la misma
/// transición que el UPDATE con SKIP LOCKED. La exclusión real la cubren las pruebas de
/// integración de ExportJobQueue.</summary>
internal sealed class InMemoryExportJobQueue : IExportJobQueue
{
    public List<ExportJob> Jobs { get; } = [];

    public DateTimeOffset? LastPurgeCutoff { get; private set; }

    public void Add(ExportJob job) => Jobs.Add(job);

    public Task<int> CountPendingAsync(
        Guid tenantId, Guid requestedBy, CancellationToken cancellationToken) =>
        Task.FromResult(Jobs.Count(job =>
            job.TenantId == tenantId
            && job.RequestedBy == requestedBy
            && job.Status is ExportJobStatus.Pending or ExportJobStatus.Processing));

    public Task<ExportJob?> ClaimNextAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var job = Jobs
            .Where(candidate => candidate.IsClaimable(now))
            .OrderBy(candidate => candidate.NextAttemptAt)
            .FirstOrDefault();
        job?.Claim(now);
        return Task.FromResult(job);
    }

    public Task<int> PurgeFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        LastPurgeCutoff = cutoff;
        return Task.FromResult(0);
    }
}

/// <summary>Cuenta los guardados: "terminar es una sola transacción" (D10) se afirma como
/// exactamente un guardado. <see cref="Failure"/> simula que el guardado explota.</summary>
internal sealed class CountingQuotationsUnitOfWork : IQuotationsUnitOfWork
{
    public int Saves { get; private set; }

    public Exception? Failure { get; set; }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromException<int>(Failure);
        }

        Saves++;
        return Task.FromResult(1);
    }

    public Task<IQuotationsTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IQuotationsTransaction>(new NoOpQuotationsTransaction());

    public Task HoldCustomerReferenceAsync(Guid tenantId, Guid customerId, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public void DiscardPendingChanges()
    {
    }
}

internal sealed class RecordingExportEventPublisher : IExportEventPublisher
{
    public List<(ExportJob Job, ExportJobResult Result)> Ready { get; } = [];

    public List<ExportJob> Failed { get; } = [];

    public void PublishReady(ExportJob job, ExportJobResult result, DateTimeOffset occurredAt) =>
        Ready.Add((job, result));

    public void PublishFailed(ExportJob job, DateTimeOffset occurredAt) => Failed.Add(job);
}

internal sealed record RecordedAuditEntry(
    Guid TenantId, Guid ActorId, string Action, string ResourceId, string Outcome);

internal sealed class RecordingExportAuditPublisher : IQuotationAuditPublisher
{
    public List<RecordedAuditEntry> Entries { get; } = [];

    public void Publish(
        Guid tenantId, Guid actorId, string action, string resourceId,
        string outcome, DateTimeOffset occurredAt) =>
        Entries.Add(new RecordedAuditEntry(tenantId, actorId, action, resourceId, outcome));

    public void PublishWithDetails(
        Guid tenantId, Guid actorId, string action, string resourceId,
        string outcome, DateTimeOffset occurredAt, IReadOnlyDictionary<string, string?> details) =>
        Entries.Add(new RecordedAuditEntry(tenantId, actorId, action, resourceId, outcome));

    public void PublishByIntegration(
        Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
        Entries.Add(new RecordedAuditEntry(tenantId, Guid.Empty, action, resourceId, outcome));

    public void PublishBySystem(
        Guid tenantId, string action, string resourceId, string outcome, DateTimeOffset occurredAt) =>
        Entries.Add(new RecordedAuditEntry(tenantId, Guid.Empty, action, resourceId, outcome));
}

internal sealed class StubExportJobProcessor(
    ExportJobKind kind, Func<ExportJob, ExportJobResult> process) : IExportJobProcessor
{
    public static readonly DateTimeOffset LinkExpiresAt = new(2026, 9, 13, 15, 30, 0, TimeSpan.Zero);

    public static readonly Guid StoredFileId = new("0193f2a0-7c11-7d2e-9b3a-5e4f6a7b8c9d");

    public int Calls { get; private set; }

    public ExportJobKind Kind { get; } = kind;

    public Task<ExportJobResult> ProcessAsync(ExportJob job, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(process(job));
    }

    public static StubExportJobProcessor Succeeding(ExportJobKind kind, int rowCount = 3) =>
        new(kind, _ => new ExportJobResult(
            "cotizaciones-2026-09-12-1530.xlsx", rowCount, StoredFileId, LinkExpiresAt));

    public static StubExportJobProcessor Throwing(ExportJobKind kind, Exception failure) =>
        new(kind, _ => throw failure);
}

/// <summary>Un reloj que la prueba adelanta: el backoff se afirma en minutos exactos.</summary>
internal sealed class MutableClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}

/// <summary>Anota lo que se escribe en vez de armar un Excel: lo que verifican las pruebas de los
/// procesadores es qué filas y en qué orden; la forma de la hoja la cubre
/// OpenXmlExportWorkbookWriterTests.</summary>
internal sealed class RecordingExportWorkbookWriter : IExportWorkbookWriter
{
    public const string CompletedPath = "recorded-export.xlsx";

    public string? SheetName { get; private set; }

    public IReadOnlyList<ExportColumn> Columns { get; private set; } = [];

    public List<IReadOnlyList<ExportCell>> Rows { get; } = [];

    public bool Disposed { get; private set; }

    public IExportWorkbook Create(string sheetName, IReadOnlyList<ExportColumn> columns)
    {
        SheetName = sheetName;
        Columns = columns;
        return new RecordingWorkbook(this);
    }

    private sealed class RecordingWorkbook(RecordingExportWorkbookWriter owner) : IExportWorkbook
    {
        public void AppendRow(IReadOnlyList<ExportCell> cells) => owner.Rows.Add(cells);

        public string Complete() => CompletedPath;

        public void Dispose() => owner.Disposed = true;
    }
}

internal sealed record RecordedUpload(Guid TenantId, Guid FileId, ExportJobKind Kind, string FileName, string FilePath);

internal sealed class RecordingExportFileStorage : IExportFileStorage
{
    // Cada subida queda anotada: un reintento sube otro archivo y la prueba lo ve.
    public List<RecordedUpload> Uploads { get; } = [];

    public RecordedUpload? Upload => Uploads.Count == 0 ? null : Uploads[^1];

    public Exception? Failure { get; set; }

    public Task<ExportFileUpload> UploadAsync(
        Guid tenantId, Guid fileId, ExportJobKind kind, string fileName, string filePath, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromException<ExportFileUpload>(Failure);
        }

        Uploads.Add(new RecordedUpload(tenantId, fileId, kind, fileName, filePath));
        return Task.FromResult(new ExportFileUpload(StubExportJobProcessor.LinkExpiresAt));
    }
}

/// <summary>El partidor de teléfonos del Excel de pedidos (spec 2026-11-25): sólo parte lo que la prueba le
/// enseña, y anota qué se le preguntó.</summary>
internal sealed class StubQuotationPhoneNumbers(IReadOnlyDictionary<string, string>? nationalNumbers = null)
    : IQuotationPhoneNumbers
{
    public List<string> Calls { get; } = [];

    public string? NationalNumberOf(string phone)
    {
        Calls.Add(phone);
        return nationalNumbers is not null && nationalNumbers.TryGetValue(phone, out var national) ? national : null;
    }
}

/// <summary>El layout de columnas del Excel de pedidos en memoria (spec 2026-09-24). Anota cuántas
/// veces se preguntó: el processor lo resuelve una vez por job, y el conteo es la aserción.</summary>
internal sealed class InMemoryOrdersExportLayoutRepository : IOrdersExportLayoutRepository
{
    public List<OrdersExportLayout> Layouts { get; } = [];

    public int FindCalls { get; private set; }

    public Task<OrdersExportLayout?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        FindCalls++;
        return Task.FromResult(Layouts.FirstOrDefault(layout => layout.TenantId == tenantId));
    }

    public void Add(OrdersExportLayout layout) => Layouts.Add(layout);
}
