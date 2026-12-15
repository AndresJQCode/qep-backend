using BuildingBlocks.Domain;

namespace Modules.Invoicing.Domain;

/// <summary>
/// Regla de negocio de Facturación electrónica: <c>ApiExceptionHandler</c> la responde 422 con su código. Calco de
/// <c>StoreDomainException</c>: puede marcar campos, y entonces sale con su código <b>y</b> el mapa <c>errors</c> por campo
/// (<see cref="IHasFieldErrors"/>), el único 422 que el formulario sabe leer para marcar el input.
/// </summary>
public sealed class InvoicingDomainException : DomainException, IHasFieldErrors
{
    private static readonly IReadOnlyDictionary<string, string[]> NoFieldErrors =
        new Dictionary<string, string[]>(StringComparer.Ordinal);

    public InvoicingDomainException(
        string code,
        string message,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null)
        : base(code, message) =>
        FieldErrors = fieldErrors ?? NoFieldErrors;

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }
}
