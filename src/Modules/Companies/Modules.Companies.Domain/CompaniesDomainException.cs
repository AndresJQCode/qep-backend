using BuildingBlocks.Domain;

namespace Modules.Companies.Domain;

/// <summary>
/// Regla de negocio de Companies: <c>ApiExceptionHandler</c> la responde 422 con su código. Puede marcar campos con el
/// mapa <c>errors</c>, como <c>CustomersDomainException</c>.
/// </summary>
public sealed class CompaniesDomainException : DomainException, IHasFieldErrors
{
    private static readonly IReadOnlyDictionary<string, string[]> NoFieldErrors =
        new Dictionary<string, string[]>(StringComparer.Ordinal);

    public CompaniesDomainException(
        string code,
        string message,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null)
        : base(code, message) =>
        FieldErrors = fieldErrors ?? NoFieldErrors;

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }
}
