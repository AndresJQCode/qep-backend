using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>
/// Una fila de la lista de llamadas fallidas: lo que la pantalla necesita para elegir cuál abrir. <b>Sin el curl ni la respuesta</b>: llevan
/// datos del cliente y una página de 25 pasaría de los 900 KB; se piden de a una con <see cref="InvoicingCallFailureDetailDto"/>.
/// <paramref name="Provider"/> nunca es nulo (backend for frontend): la lista mezcla Proveedores de facturación y la pantalla pinta el
/// nombre de cada uno; uno que ya no está registrado se nombra con su clave. <paramref name="IdempotencyKey"/> y
/// <paramref name="ProviderInvoiceId"/> atan la fila a la factura; <paramref name="TraceId"/>, al log de la aplicación y a
/// <c>platform/request-log</c>.
/// </summary>
public sealed record InvoicingCallFailureSummaryDto(
    Guid Id,
    DateTimeOffset OccurredAt,
    InvoicingProviderRefDto Provider,
    string Operation,
    string Method,
    string Path,
    int? Status,
    string Reason,
    string? IdempotencyKey,
    string? ProviderInvoiceId,
    string? TraceId)
{
    internal static InvoicingCallFailureSummaryDto From(InvoicingCallFailure failure, InvoiceDtoReader reader) =>
        new(
            failure.Id,
            failure.OccurredAt,
            reader.ProviderRefOf(failure.ProviderKey),
            failure.Operation,
            failure.Method,
            failure.Path,
            failure.Status,
            failure.Reason,
            failure.IdempotencyKey,
            failure.ProviderInvoiceId,
            failure.TraceId);
}

public sealed record InvoicingCallFailurePageDto(IReadOnlyList<InvoicingCallFailureSummaryDto> Items, int Total, int Page, int PageSize);

/// <summary>
/// La falla completa: el resumen más el <c>curl</c> de la petición (con las credenciales enmascaradas) y la respuesta del Proveedor de facturación. Va por
/// aparte de la lista por tamaño y porque lleva datos del cliente: el <c>ToString</c> no los escribe.
/// </summary>
public sealed record InvoicingCallFailureDetailDto(
    Guid Id,
    DateTimeOffset OccurredAt,
    InvoicingProviderRefDto Provider,
    string Operation,
    string Method,
    string Path,
    int? Status,
    string Reason,
    string? IdempotencyKey,
    string? ProviderInvoiceId,
    string? TraceId,
    string RequestCurl,
    string? ResponseBody)
{
    internal static InvoicingCallFailureDetailDto From(InvoicingCallFailure failure, InvoiceDtoReader reader) =>
        new(
            failure.Id,
            failure.OccurredAt,
            reader.ProviderRefOf(failure.ProviderKey),
            failure.Operation,
            failure.Method,
            failure.Path,
            failure.Status,
            failure.Reason,
            failure.IdempotencyKey,
            failure.ProviderInvoiceId,
            failure.TraceId,
            failure.RequestCurl,
            failure.ResponseBody);

    public override string ToString() => "InvoicingCallFailureDetailDto { }";
}
