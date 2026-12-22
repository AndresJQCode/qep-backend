using BuildingBlocks.Domain;

namespace Modules.Store.Domain;

/// <summary>
/// Regla de negocio de Store: <c>ApiExceptionHandler</c> la responde 422 con su código. Calco de <c>HrDomainException</c>: puede
/// marcar campos, y entonces sale con su código <b>y</b> el mapa <c>errors</c> por campo (<see cref="IHasFieldErrors"/>), el único
/// 422 que el formulario sabe leer para marcar el input.
/// </summary>
public sealed class StoreDomainException : DomainException, IHasFieldErrors
{
    private static readonly IReadOnlyDictionary<string, string[]> NoFieldErrors =
        new Dictionary<string, string[]>(StringComparer.Ordinal);

    public StoreDomainException(
        string code,
        string message,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null)
        : base(code, message) =>
        FieldErrors = fieldErrors ?? NoFieldErrors;

    /// <summary>Cuando el error de Store traduce otro de un módulo vecino: la excepción original se conserva para el diagnóstico.</summary>
    public StoreDomainException(string code, string message, Exception innerException)
        : base(code, message, innerException) =>
        FieldErrors = NoFieldErrors;

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }

    /// <summary>El motor rechazó el pedido porque el cliente que la tienda resolvió ya no sirve (una fusión en medio). No sale por el
    /// cable: el checkout lo usa para volver a resolverlo, porque el comprador no eligió cliente.</summary>
    public bool CustomerUnavailable { get; init; }
}
