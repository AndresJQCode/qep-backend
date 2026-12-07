using BuildingBlocks.Domain;

namespace Modules.Wms.Domain;

/// <summary>Regla de negocio de Bodegas: <c>ApiExceptionHandler</c> la responde 422 con su código.</summary>
public sealed class WmsDomainException : DomainException, IHasFieldErrors
{
    private static readonly IReadOnlyDictionary<string, string[]> NoFieldErrors =
        new Dictionary<string, string[]>(StringComparer.Ordinal);

    public WmsDomainException(string code, string message)
        : base(code, message)
    {
        FieldErrors = NoFieldErrors;
    }

    /// <summary>Cuando el 422 envuelve una falla de la base (un índice único traducido en <c>WmsUnitOfWork</c>): la causa queda
    /// en <c>platform.request_failures</c>.</summary>
    public WmsDomainException(string code, string message, Exception innerException)
        : base(code, message, innerException)
    {
        FieldErrors = NoFieldErrors;
    }

    /// <summary>Spec 2026-12-07 (perfil operativo): el 422 sale con su código <b>y</b> el mapa <c>errors</c> por campo
    /// (<c>profile.operators[0].memberId</c>), el único que el formulario sabe leer para marcar el input. Como
    /// <c>CatalogDomainException</c>; los demás constructores lo dejan vacío, así que ningún 422 de hoy cambia de forma.</summary>
    public WmsDomainException(string code, string message, IReadOnlyDictionary<string, string[]> fieldErrors)
        : base(code, message)
    {
        ArgumentNullException.ThrowIfNull(fieldErrors);
        FieldErrors = fieldErrors;
    }

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }
}
