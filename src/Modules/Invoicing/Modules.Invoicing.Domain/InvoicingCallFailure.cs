using BuildingBlocks.Domain;

namespace Modules.Invoicing.Domain;

/// <summary>
/// Una llamada a un Proveedor de facturación que falló (spec 2026-12-16): el <c>curl</c> de la petición, con las credenciales ya
/// enmascaradas por su adaptador, y lo que contestó. Append-only: se crea y no se muta; lo único que se hace después es borrarla cuando
/// pasa de 7 días. Una llamada que responde bien no se guarda nunca. <see cref="RequestCurl"/> y <see cref="ResponseBody"/> llevan datos
/// del cliente: la lista no los devuelve y el <c>ToString</c> no los escribe.
/// </summary>
public sealed class InvoicingCallFailure
{
    public const int ProviderKeyMaxLength = 40;
    public const int MethodMaxLength = 10;
    public const int PathMaxLength = 500;
    public const int ReasonMaxLength = 60;
    public const int TraceIdMaxLength = 120;

    /// <summary>El tope de la clave de idempotencia que viaja en la petición (el mismo de la factura).</summary>
    public const int IdempotencyKeyMaxLength = 30;

    /// <summary>El tope del id que el Proveedor de facturación le da a una factura.</summary>
    public const int ProviderInvoiceIdMaxLength = 100;

    public const int OperationMaxLength = 40;
    public const int RequestCurlMaxLength = 30_000;
    public const int ResponseBodyMaxLength = 8_000;

    private InvoicingCallFailure()
    {
        ProviderKey = string.Empty;
        Operation = string.Empty;
        Method = string.Empty;
        Path = string.Empty;
        Reason = string.Empty;
        RequestCurl = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    /// <summary>La clave del Proveedor de facturación al que se llamó.</summary>
    public string ProviderKey { get; private set; }

    public Guid ConnectionId { get; private set; }

    /// <summary>El nombre de la operación, como la declara su Proveedor de facturación.</summary>
    public string Operation { get; private set; }

    public string Method { get; private set; }

    /// <summary>La ruta del Proveedor de facturación con su query: la identificación de un cliente puede viajar en ella.</summary>
    public string Path { get; private set; }

    /// <summary>Null si no hubo respuesta (timeout o red).</summary>
    public int? Status { get; private set; }

    /// <summary><c>http_400</c>, <c>timeout</c>, <c>network</c>, <c>credentials_rejected</c>…</summary>
    public string Reason { get; private set; }

    /// <summary>La de la factura que se intentó crear: la une con <c>invoicing.invoices</c> y con su pedido.</summary>
    public string? IdempotencyKey { get; private set; }

    /// <summary>El id que el Proveedor de facturación le dio a la factura, en el sellado y sus errores.</summary>
    public string? ProviderInvoiceId { get; private set; }

    public string RequestCurl { get; private set; }

    public string? ResponseBody { get; private set; }

    public Guid? SubjectId { get; private set; }

    /// <summary>El mismo de <c>platform.request_failures</c> y del log de la aplicación.</summary>
    public string? TraceId { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    public static InvoicingCallFailure Create(
        Guid tenantId,
        string providerKey,
        Guid connectionId,
        string operation,
        string method,
        string path,
        int? status,
        string reason,
        string? idempotencyKey,
        string? providerInvoiceId,
        string requestCurl,
        string? responseBody,
        Guid? subjectId,
        string? traceId,
        DateTimeOffset occurredAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(providerKey.Length, ProviderKeyMaxLength);
        return new InvoicingCallFailure
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ProviderKey = providerKey,
            ConnectionId = connectionId,
            Operation = Fit(operation, OperationMaxLength) ?? "unknown",
            Method = Fit(method, MethodMaxLength) ?? "?",
            Path = Fit(path, PathMaxLength) ?? "/",
            Status = status,
            Reason = Fit(reason, ReasonMaxLength) ?? "unknown",
            IdempotencyKey = Fit(idempotencyKey, IdempotencyKeyMaxLength),
            ProviderInvoiceId = Fit(providerInvoiceId, ProviderInvoiceIdMaxLength),
            RequestCurl = Fit(requestCurl, RequestCurlMaxLength) ?? string.Empty,
            ResponseBody = Fit(responseBody, ResponseBodyMaxLength),
            SubjectId = subjectId,
            TraceId = Fit(traceId, TraceIdMaxLength),
            OccurredAt = occurredAt,
        };
    }

    /// <summary>Datos del cliente: nada de la fila sale en un texto.</summary>
    public override string ToString() => "InvoicingCallFailure { }";

    private static string? Fit(string? value, int maxLength) =>
        string.IsNullOrWhiteSpace(value) ? null : SnapshotText.Fit(value, maxLength);
}
