using System.Diagnostics.CodeAnalysis;

namespace Modules.Invoicing.Application;

/// <summary>Lo que un DTO de facturación necesita saber de una fila y la fila no trae: cómo se llama su proveedor y el código vigente de
/// un código guardado.</summary>
public sealed class InvoiceDtoReader(IEnumerable<IInvoicingProvider> providers, InvoicingStoredCodes codes)
{
    /// <summary>Uno que ya no está registrado se nombra con su clave.</summary>
    public InvoicingProviderRefDto ProviderRefOf(string providerKey) => InvoiceSupport.ProviderRefOf(providers, providerKey);

    /// <inheritdoc cref="InvoicingStoredCodes.Neutral"/>
    [return: NotNullIfNotNull(nameof(stored))]
    public string? Neutral(string? stored) => codes.Neutral(stored);
}
