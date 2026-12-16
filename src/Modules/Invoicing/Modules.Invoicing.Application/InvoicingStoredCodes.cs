using System.Diagnostics.CodeAnalysis;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.Application;

/// <summary>Un código con el que quedó guardada una fila y el que significa hoy. Los de otro módulo los registra Bootstrapper: este módulo no
/// sabe de quién son.</summary>
public sealed record InvoicingStoredCodeAlias(string Stored, string Code);

/// <summary>
/// Los <c>error_code</c> de las filas son datos de un documento legal y no se reescriben; al leerlos se traducen al código vigente, para que
/// la pantalla sólo conozca uno. Se aplica al armar los DTO: las comparaciones internas sobre lo guardado no cambian.
/// </summary>
public sealed class InvoicingStoredCodes
{
    // Los que la mudanza de las tandas alcanzó a escribir con el nombre anterior al contrato.
    private static readonly InvoicingStoredCodeAlias[] Own =
    [
        new("invoicing.invoice_batch.size", InvoicingErrorCodes.InvoiceBatchSize),
        new("invoicing.invoice_batch.orders", InvoicingErrorCodes.InvoiceBatchOrders),
        new("invoicing.invoice_batch.not_found", InvoicingErrorCodes.InvoiceBatchNotFound),
        new("invoicing.invoice_batch.forbidden", InvoicingErrorCodes.InvoiceBatchForbidden),
        new("invoicing.invoice_batch.order_in_progress", InvoicingErrorCodes.InvoiceBatchOrderInProgress),
        new("invoicing.unavailable", InvoicingErrorCodes.ProviderUnavailable),
    ];

    private readonly Dictionary<string, string> _codes;

    public InvoicingStoredCodes(IEnumerable<InvoicingStoredCodeAlias> aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        // Dos alias del mismo código guardado son un error de registro: ToDictionary lanza.
        _codes = Own.Concat(aliases).ToDictionary(alias => alias.Stored, alias => alias.Code, StringComparer.Ordinal);
    }

    /// <summary>El código vigente de un código guardado; el mismo si nadie lo conoce.</summary>
    [return: NotNullIfNotNull(nameof(stored))]
    public string? Neutral(string? stored) => stored is null ? null : _codes.GetValueOrDefault(stored, stored);
}
