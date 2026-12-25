using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El procesador de cotizaciones: lee por lotes con el mismo filtro que el listado, escribe las
/// columnas de la tabla en su orden y sube el archivo con el id del job. Y clasifica sus fallos
/// (D11): lo que no se arregla reintentando es definitivo.
/// </summary>
public sealed class QuotationsExportProcessorTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly Guid ClientId = Guid.CreateVersion7();
    private static readonly MemberId AdvisorId = new(Guid.CreateVersion7());
    private static readonly DateTimeOffset Now = new(2026, 9, 12, 15, 30, 0, TimeSpan.Zero);
    private static readonly DateOnly From = new(2026, 1, 1);
    private static readonly DateOnly To = new(2026, 9, 12);

    // El rango guardado en el job, cortado en el día de Bogotá al procesar (spec 2026-09-17, punto 3).
    private static readonly DateTimeOffset FromUtc = new(2026, 1, 1, 5, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset BeforeUtc = new(2026, 9, 13, 5, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task WritesTheListColumnsInTheirOrder()
    {
        var writer = new RecordingExportWorkbookWriter();
        var processor = NewProcessor(new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), writer);

        await processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Cotizaciones", writer.SheetName);
        Assert.Equal(
            ["Numero", "Fecha", "Cliente", "Asesor", "Estado", "Moneda", "Total"],
            writer.Columns.Select(column => column.Header));
        var row = Assert.Single(writer.Rows);
        Assert.Equal("QUO-2026-0001", row[0].Text);
        // Now es 15:30 UTC: 10:30 en Bogotá, sin offset (spec 2026-09-17, punto 8a).
        Assert.Equal("2026-09-12 10:30", row[1].Text);
        Assert.Equal("Ferretería El Tornillo", row[2].Text);
        // El nombre, igual que la tabla (spec 2026-09-11, D1, nota del 2026-09-14).
        Assert.Equal("Asesora Uno", row[3].Text);
        // La etiqueta de la tabla, no el nombre del enum (spec 2026-09-13, A7).
        Assert.Equal("Borrador", row[4].Text);
        Assert.Equal("COP", row[5].Text);
        Assert.Equal(0m, row[6].Number);
        Assert.Null(row[6].Text);
        Assert.True(writer.Disposed);
    }

    // D-R7: la fecha de texto sigue el formato del tenant; el total sigue siendo número.
    [Fact]
    public async Task CreatedAtUsesTheTenantDateFormat()
    {
        var writer = new RecordingExportWorkbookWriter();
        var directory = new StubTenantDirectory();
        directory.Regional = directory.Regional! with { DateFormat = "dd/MM/yyyy" };
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), writer, tenantDirectory: directory);

        await processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        var row = Assert.Single(writer.Rows);
        Assert.Equal("12/09/2026 10:30", row[1].Text);
        Assert.Null(row[6].Text);
        Assert.Equal(0m, row[6].Number);
    }

    [Fact]
    public async Task WithoutRegionalSettingsCreatedAtIsDayFirst()
    {
        var writer = new RecordingExportWorkbookWriter();
        var directory = new StubTenantDirectory { Regional = null };
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), writer, tenantDirectory: directory);

        await processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("12/09/2026 10:30", Assert.Single(writer.Rows)[1].Text);
    }

    // Sin nombre en la membresía (owner, sembrados) el archivo cae al correo, igual que la tabla.
    [Fact]
    public async Task WritesTheAdvisorEmailWhenTheMemberHasNoName()
    {
        var writer = new RecordingExportWorkbookWriter();
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")),
            writer,
            advisors: new StubQuotationAdvisorLookup("asesora@qcode.co"));

        await processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("asesora@qcode.co", Assert.Single(writer.Rows)[3].Text);
    }

    // D8: la memoria queda acotada al lote. Mil y una filas son dos consultas.
    [Fact]
    public async Task ReadsInBatchesOfAThousandUntilAShortBatch()
    {
        var quotations = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewQuotation($"QUO-2026-{number:0000}"))
            .ToArray();
        var repository = new StubQuotationListRepository(quotations);
        var writer = new RecordingExportWorkbookWriter();

        var result = await NewProcessor(repository, writer).ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(2, repository.ExportCalls);
        Assert.Equal(ExportJobLimits.BatchSize + 1, result.RowCount);
        Assert.Equal(ExportJobLimits.BatchSize + 1, writer.Rows.Count);
    }

    // Keyset (D8): cada lote pide lo que viene después de la última fila del anterior, nunca un
    // offset. Todas del mismo instante: el número desempata, de mayor a menor.
    [Fact]
    public async Task EachBatchStartsAfterTheLastRowOfThePreviousOne()
    {
        var quotations = Enumerable.Range(1, ExportJobLimits.BatchSize + 1)
            .Select(number => NewQuotation($"QUO-2026-{number:0000}"))
            .ToArray();
        var repository = new StubQuotationListRepository(quotations);

        await NewProcessor(repository).ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal(
            new QuotationExportCursor?[] { null, new QuotationExportCursor(Now, "QUO-2026-0002") },
            repository.ExportCursors);
    }

    [Fact]
    public async Task UploadsTheExportWithItsOwnFileIdAndReturnsWhatTheEmailNeeds()
    {
        var storage = new RecordingExportFileStorage();
        var job = NewJob();
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), storage: storage);

        var result = await processor.ProcessAsync(job, TestContext.Current.CancellationToken);

        var upload = storage.Upload!;
        Assert.Equal(TenantId, upload.TenantId);
        Assert.Equal(ExportJobKind.Quotations, upload.Kind);
        Assert.NotEqual(Guid.Empty, upload.FileId);
        Assert.NotEqual(job.Id, upload.FileId);
        Assert.Equal("cotizaciones-2026-09-12-1030.xlsx", upload.FileName);
        Assert.Equal(RecordingExportWorkbookWriter.CompletedPath, upload.FilePath);
        Assert.Equal(
            new ExportJobResult(
                "cotizaciones-2026-09-12-1030.xlsx",
                1,
                upload.FileId,
                StubExportJobProcessor.LinkExpiresAt),
            result);
    }

    // Storage no admite repetir el id de un archivo: cada intento sube el suyo y el reintento no pisa al anterior.
    [Fact]
    public async Task EachRunUploadsANewFile()
    {
        var storage = new RecordingExportFileStorage();
        var job = NewJob();
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), storage: storage);

        await processor.ProcessAsync(job, TestContext.Current.CancellationToken);
        await processor.ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal(2, storage.Uploads.Select(upload => upload.FileId).Distinct().Count());
    }

    [Fact]
    public async Task FiltersWithWhatTheRequestStored()
    {
        var repository = new StubQuotationListRepository(NewQuotation("QUO-2026-0001"));
        var job = NewJob(new QuotationsExportFilters(ClientId, AdvisorId.Value, "sent", From, To, null, "0001"));

        await NewProcessor(repository).ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal(
            new RecordedExportSearch(ClientId, ClientIds: null, AdvisorId, QuotationStatus.Sent, FromUtc, BeforeUtc, "0001"),
            repository.LastExportSearch);
    }

    // Spec 2026-09-17, punto 8a: la celda y el nombre del archivo van en la hora del tenant. Creada y
    // exportada el 31 de diciembre a las 23:00 en Bogotá, nada en el archivo dice 2027.
    [Fact]
    public async Task WritesTheDateAndTheFileNameInTheTenantsLocalTime()
    {
        var newYearsEveInBogota = new DateTimeOffset(2027, 1, 1, 4, 0, 0, TimeSpan.Zero);
        var writer = new RecordingExportWorkbookWriter();
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001", newYearsEveInBogota)),
            writer,
            tenantClock: new FixedTenantClock(newYearsEveInBogota));

        var result = await processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("2026-12-31 23:00", Assert.Single(writer.Rows)[1].Text);
        Assert.Equal("cotizaciones-2026-12-31-2300.xlsx", result.FileName);
    }

    // Spec 2026-11-22 (i18n): en España la cotización es «presupuesto» y el asesor, «comercial» (owner,
    // 2026-11-22). La hoja, el archivo y esa columna siguen el idioma del tenant.
    [Fact]
    public async Task InSpainTheSheetAndTheFileSpeakOfBudgets()
    {
        var writer = new RecordingExportWorkbookWriter();
        var directory = new StubTenantDirectory();
        directory.Regional = directory.Regional! with { Language = "es-ES" };
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), writer, tenantDirectory: directory);

        var result = await processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken);

        Assert.Equal("Presupuestos", writer.SheetName);
        Assert.Equal("presupuestos-2026-09-12-1030.xlsx", result.FileName);
        Assert.Equal(
            ["Numero", "Fecha", "Cliente", "Comercial", "Estado", "Moneda", "Total"],
            writer.Columns.Select(column => column.Header));
    }

    // Había filas al pedir y ya no al procesar: reintentar da lo mismo.
    [Fact]
    public async Task NoRowsWhenItRunsIsDefinitiveAndUploadsNothing()
    {
        var writer = new RecordingExportWorkbookWriter();
        var storage = new RecordingExportFileStorage();
        var processor = NewProcessor(new StubQuotationListRepository(), writer, storage);

        var error = await Assert.ThrowsAsync<ExportJobDefinitiveException>(() =>
            processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken));

        Assert.StartsWith("Empty:", error.Message, StringComparison.Ordinal);
        Assert.Null(storage.Upload);
        // El temporal se borra también en este camino, que sale antes de Complete().
        Assert.True(writer.Disposed);
    }

    [Fact]
    public async Task UnreadableFiltersAreDefinitive()
    {
        var job = ExportJob.Enqueue(
            Guid.CreateVersion7(), TenantId, Guid.CreateVersion7(), ExportJobKind.Quotations, "not json", Now);

        await Assert.ThrowsAsync<ExportJobDefinitiveException>(() =>
            NewProcessor(new StubQuotationListRepository(NewQuotation("QUO-2026-0001")))
                .ProcessAsync(job, TestContext.Current.CancellationToken));
    }

    // Spec 2026-12-24 (756): el filtro `kind` se retiró; un trabajo encolado antes, con cualquier valor guardado, sale igual.
    [Theory]
    [InlineData("All")]
    [InlineData("Project")]
    [InlineData("Other")]
    public async Task AnOldJobWithAStoredKindStillRuns(string kind)
    {
        var job = ExportJob.Enqueue(
            Guid.CreateVersion7(),
            TenantId,
            Guid.CreateVersion7(),
            ExportJobKind.Quotations,
            $$"""{"CreatedFrom":"{{From:yyyy-MM-dd}}","CreatedTo":"{{To:yyyy-MM-dd}}","Kind":"{{kind}}"}""",
            Now);

        var result = await NewProcessor(new StubQuotationListRepository(NewQuotation("QUO-2026-0001")))
            .ProcessAsync(job, TestContext.Current.CancellationToken);

        Assert.Equal(1, result.RowCount);
    }

    [Fact]
    public async Task AStoredStatusThatNoLongerExistsIsDefinitive()
    {
        // Un estado que el enum no tiene (Approved volvió con el spec 2026-12-15, así que ya no sirve de ejemplo).
        var job = NewJob(new QuotationsExportFilters(null, null, "Rejected", From, To, null, null));

        await Assert.ThrowsAsync<ExportJobDefinitiveException>(() =>
            NewProcessor(new StubQuotationListRepository(NewQuotation("QUO-2026-0001")))
                .ProcessAsync(job, TestContext.Current.CancellationToken));
    }

    // R2 caído no es definitivo: la excepción sube tal cual y el runner reintenta. El temporal se
    // borra igual.
    [Fact]
    public async Task AStorageFailureIsTransientAndStillDisposesTheWorkbook()
    {
        var writer = new RecordingExportWorkbookWriter();
        var storage = new RecordingExportFileStorage { Failure = new IOException("r2 unavailable") };
        var processor = NewProcessor(
            new StubQuotationListRepository(NewQuotation("QUO-2026-0001")), writer, storage);

        await Assert.ThrowsAsync<IOException>(() =>
            processor.ProcessAsync(NewJob(), TestContext.Current.CancellationToken));

        Assert.True(writer.Disposed);
    }

    private static ExportJob NewJob(QuotationsExportFilters? filters = null) =>
        ExportJob.Enqueue(
            Guid.CreateVersion7(),
            TenantId,
            Guid.CreateVersion7(),
            ExportJobKind.Quotations,
            ExportJobFilters.Serialize(filters ?? new QuotationsExportFilters(null, null, null, From, To, null, null)),
            Now);

    private static Quotation NewQuotation(string number, DateTimeOffset? createdAt = null) =>
        Quotation.Create(
            QuotationId.New(),
            TenantId,
            number,
            ClientId,
            AdvisorId,
            validUntil: null,
            paymentMethod: null,
            notes: null,
            QuotationParties.Empty,
            billingAccount: null,
            defaultCurrency: "COP",
            customerVatSurplus: false,
            customerWithholdings: [],
            MunicipalContext.None,
            AdvisorId,
            createdAt ?? Now);

    private static QuotationsExportProcessor NewProcessor(
        StubQuotationListRepository repository,
        RecordingExportWorkbookWriter? writer = null,
        RecordingExportFileStorage? storage = null,
        StubQuotationAdvisorLookup? advisors = null,
        FixedTenantClock? tenantClock = null,
        StubTenantDirectory? tenantDirectory = null) =>
        new(repository,
            new StubQuotationCustomerLookup(new QuotationCustomerRef(
                ClientId, TenantId, "CUC-001", IsActive: true, "Ferretería El Tornillo",
                "3001234567", "Calle 1 # 2-3", WithRetention: false, VatSurplus: false)),
            advisors ?? new StubQuotationAdvisorLookup("asesora@qcode.co", "Asesora Uno"),
            writer ?? new RecordingExportWorkbookWriter(),
            storage ?? new RecordingExportFileStorage(),
            tenantClock ?? new FixedTenantClock(Now),
            tenantDirectory ?? IsoDateDirectory());

    // El formato por defecto de las pruebas es ISO: así las que afirman «2026-09-12 10:30» no
    // dependen del formato de día primero que trae el doble por omisión.
    private static StubTenantDirectory IsoDateDirectory()
    {
        var directory = new StubTenantDirectory();
        directory.Regional = directory.Regional! with { DateFormat = "yyyy-MM-dd" };
        return directory;
    }
}
