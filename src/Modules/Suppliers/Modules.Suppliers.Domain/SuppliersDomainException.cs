using BuildingBlocks.Domain;

namespace Modules.Suppliers.Domain;

/// <summary>
/// Regla de negocio de Suppliers: <c>ApiExceptionHandler</c> la responde 422 con su código. Puede marcar campos con el
/// mapa <c>errors</c> (spec 2026-11-28, tipo de documento por país), como <c>CustomersDomainException</c>.
/// </summary>
public sealed class SuppliersDomainException : DomainException, IHasFieldErrors
{
    private static readonly IReadOnlyDictionary<string, string[]> NoFieldErrors =
        new Dictionary<string, string[]>(StringComparer.Ordinal);

    public SuppliersDomainException(
        string code,
        string message,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null)
        : base(code, message) =>
        FieldErrors = fieldErrors ?? NoFieldErrors;

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }
}
