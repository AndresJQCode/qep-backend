using System.Globalization;
using BuildingBlocks.Domain.Localization;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Arma el Excel del listado de cotizaciones en el worker (D7, D8). Lee por lotes de mil con keyset
/// y el mismo filtro que la tabla —<c>FilteredQuery</c> y <see cref="QuotationListing"/>—, escribe
/// cada lote en streaming y sube el archivo con el id del job.
/// </summary>
public sealed class QuotationsExportProcessor(
    IQuotationRepository repository,
    IQuotationCustomerLookup customerLookup,
    IQuotationAdvisorLookup advisorLookup,
    IExportWorkbookWriter writer,
    IExportFileStorage storage,
    ITenantClock tenantClock,
    ITenantDirectory tenantDirectory)
    : IExportJobProcessor
{
    public const string SheetName = "Cotizaciones";

    public const string FilePrefix = "cotizaciones";

    /// <summary>Spec 2026-11-22 (i18n): en España la cotización es «presupuesto» (owner). Tiene que coincidir
    /// con el diccionario <c>es-ES</c> del frontend y con <c>QuotationsExportKindText</c> de Notifications.</summary>
    public const string SpainSheetName = "Presupuestos";

    public const string SpainFilePrefix = "presupuestos";

    /// <summary>Las de la tabla del listado, en su orden (D8), con la moneda aparte del total
    /// —la tabla la pinta junto al importe y en una planilla tiene que poder filtrarse—. Sin
    /// tildes, como Reporting. Anchos fijos: medir el contenido obligaría a recorrerlo dos veces;
    /// Fecha cabe entera con cualquiera de los tres formatos del tenant más " HH:mm" (16 caracteres).</summary>
    public static readonly IReadOnlyList<ExportColumn> Columns =
    [
        new("Numero", 16),
        new("Fecha", 34),
        new("Cliente", 40),
        new("Asesor", 32),
        new("Estado", 12),
        new("Moneda", 10),
        new("Total", 16),
    ];

    /// <summary>Las mismas, con «Comercial» en lugar de «Asesor» (glosario de España, owner 2026-11-22).</summary>
    public static readonly IReadOnlyList<ExportColumn> SpainColumns =
        [.. Columns.Select(column => column.Header == "Asesor" ? column with { Header = "Comercial" } : column)];

    public ExportJobKind Kind => ExportJobKind.Quotations;

    public async Task<ExportJobResult> ProcessAsync(ExportJob job, CancellationToken cancellationToken)
    {
        var filters = ExportJobFilters.Read<QuotationsExportFilters>(job);
        var status = ParseStatus(filters.Status);
        var kind = ParseKind(filters.Kind);
        var advisorId = filters.AdvisorId is { } advisor ? new MemberId(advisor) : (MemberId?)null;
        // El NIT se resuelve al generar, no al pedir: el archivo refleja los clientes de ahora.
        var clientIds = await QuotationListing.ResolveClientIdsByNitAsync(
            customerLookup, job.TenantId, filters.ClientNit, cancellationToken);
        // Un calendario por job (spec 2026-09-17): corta el rango guardado en el día del tenant.
        var calendar = await tenantClock.GetAsync(job.TenantId, cancellationToken);
        var created = TenantDayRange.Of(calendar, filters.CreatedFrom, filters.CreatedTo);
        var generatedAt = calendar.UtcNow;
        // Una lectura por job: la fecha de texto sigue el formato del tenant (spec 2026-10-23, D-R7).
        var settings = await tenantDirectory.GetRegionalSettingsAsync(
            new TenantId(job.TenantId), cancellationToken);
        var dateTimePattern = RegionalDateFormat.WithTime(settings?.DateFormat);
        // El archivo es del tenant, no de quien lo pidió: va en el idioma del tenant (spec 2026-11-22).
        var spain = SupportedLanguages.OrDefault(settings?.Language) == SupportedLanguages.SpainSpanish;

        using var workbook = writer.Create(spain ? SpainSheetName : SheetName, spain ? SpainColumns : Columns);
        var rowCount = await ExportBatchLoop.WriteAllAsync<Quotation, QuotationExportCursor>(
            workbook,
            (after, limit, ct) => repository.ListForExportAsync(
                job.TenantId,
                filters.ClientId,
                clientIds,
                advisorId,
                status,
                created.From,
                created.Before,
                filters.QuotationNumber,
                kind,
                after,
                limit,
                ct),
            async (batch, ct) =>
            {
                var rows = await QuotationListing.ToListItemsAsync(
                    customerLookup, advisorLookup, job.TenantId, batch, ct);
                return rows.Select(row => ToCells(row, calendar, dateTimePattern));
            },
            quotation => new QuotationExportCursor(quotation.CreatedAt, quotation.QuotationNumber),
            cancellationToken);

        // Había filas cuando se pidió (el EXISTS del request) y ya no: reintentar da lo mismo.
        if (rowCount == 0)
        {
            throw new ExportJobDefinitiveException(
                "Empty: no quotations matched the export filters when the export ran.");
        }

        var fileName = ExportFileNames.For(spain ? SpainFilePrefix : FilePrefix, calendar.ToLocal(generatedAt));
        // Un id por intento: la fila de Storage no admite repetirlo, así que un reintento sube su propio archivo
        // y no pisa el del intento anterior (el que no llegó a cerrar el job vence solo a las 24 h).
        var fileId = Guid.CreateVersion7();
        var upload = await storage.UploadAsync(
            job.TenantId, fileId, job.Kind, fileName, workbook.Complete(), cancellationToken);
        return new ExportJobResult(fileName, rowCount, fileId, upload.ExpiresAt);
    }

    // El request ya validó el estado; si igual no se puede leer —el enum cambió entre el pedido y
    // el proceso—, reintentar no lo arregla.
    private static QuotationStatus? ParseStatus(string? status)
    {
        try
        {
            return QuotationListing.ParseStatus(status);
        }
        catch (QuotationsDomainException exception)
        {
            throw new ExportJobDefinitiveException($"UnreadableFilters: {exception.Message}", exception);
        }
    }

    // Mismo criterio que el estado: un filtro guardado que ya no se entiende no se arregla reintentando.
    private static QuotationKindFilter ParseKind(string? kind)
    {
        try
        {
            return QuotationListing.ParseKind(kind);
        }
        catch (ValidationException exception)
        {
            throw new ExportJobDefinitiveException($"UnreadableFilters: {exception.Message}", exception);
        }
    }

    private static ExportCell[] ToCells(QuotationListItemDto row, TenantCalendar calendar, string dateTimePattern) =>
    [
        ExportCell.OfText(row.QuotationNumber),
        // Texto y no celda de fecha: una fecha se muestra según la configuración regional de quien
        // abre el archivo, y ahí 03/04 deja de ser una fecha sola. En la hora del tenant, al minuto y
        // sin offset (spec 2026-09-17, punto 8a): quien lee la planilla no convierte husos. Con el
        // formato de fecha del tenant (spec 2026-10-23, D-R7); el total sigue siendo número.
        ExportCell.OfText(calendar.ToLocal(row.CreatedAt).ToString(dateTimePattern, CultureInfo.InvariantCulture)),
        ExportCell.OfText(row.ClientName),
        ExportCell.OfText(row.AdvisorName),
        // La etiqueta de la tabla (spec 2026-09-13, A7). El DTO trae el nombre del enum, que es
        // contrato de la API (QuotationMapping.cs:76); acá se vuelve al enum sólo para etiquetarlo.
        ExportCell.OfText(ExportStatusLabels.For(Enum.Parse<QuotationStatus>(row.Status))),
        ExportCell.OfText(row.Currency),
        ExportCell.OfNumber(row.Total),
    ];
}
