using FluentValidation;
using FluentValidation.Results;

namespace Modules.Invoicing.Application;

/// <summary>Lo que se busca por <c>provider</c> y <c>operation</c>: los nombres declarados, o <c>null</c> sin filtro.</summary>
internal sealed record ResolvedCallFailureFilters(string? ProviderKey, string? Operation);

internal static class InvoicingCallFailureFilters
{
    // Vacío es «sin filtro». Lo que ningún Proveedor de facturación registrado declara se rechaza con su campo, no se ignora: ignorarlo
    // mostraría resultados bajo un filtro que la pantalla cree activo. Sin mayúsculas, y se busca con el nombre declarado.
    public static ResolvedCallFailureFilters Resolve(
        IEnumerable<IInvoicingProvider> providers, string? provider, string? operation)
    {
        IInvoicingProvider[] registered = [.. providers];
        IInvoicingProvider? filtered = null;
        if (!string.IsNullOrWhiteSpace(provider))
        {
            filtered = Array.Find(registered, candidate => string.Equals(candidate.Key, provider.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw Invalid("provider", "The provider is not a registered invoicing provider.");
        }

        if (string.IsNullOrWhiteSpace(operation))
        {
            return new ResolvedCallFailureFilters(filtered?.Key, null);
        }

        var declared = (filtered is null ? registered : [filtered])
            .SelectMany(candidate => candidate.CallFailures.Operations)
            .FirstOrDefault(name => string.Equals(name, operation.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw Invalid("operation", "The operation is not one of the known operations.");
        return new ResolvedCallFailureFilters(filtered?.Key, declared);
    }

    private static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);
}
