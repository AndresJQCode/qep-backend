using System.Globalization;

namespace Modules.Invoicing.Application;

/// <summary>El paginado y la lectura de los filtros de texto de las listas de Facturación electrónica (tandas y llamadas fallidas). Los
/// valores llegan como texto: uno ilegible lo rechaza el validador con su campo, y uno fuera de rango se recorta, con la respuesta
/// diciendo el que se usó.</summary>
internal static class InvoicingPaging
{
    public const int DefaultPageSize = 25;

    public const int MaxPageSize = 100;

    /// <summary>La última página cuyo desplazamiento (<c>(page - 1) * pageSize</c>) cabe en un <c>int</c> con el tamaño máximo. Una mayor
    /// se recorta a ésta: sin el tope el producto se desborda y la consulta sale con un desplazamiento negativo (500).</summary>
    public const int MaxPage = int.MaxValue / MaxPageSize;

    public static int NormalizePage(int page) => Math.Clamp(page, 1, MaxPage);

    public static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => DefaultPageSize,
        > MaxPageSize => MaxPageSize,
        _ => pageSize,
    };

    public static bool TryInt(string? value, out int result) =>
        int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    /// <summary>Un instante sin offset (<c>2026-11-21</c>) es UTC.</summary>
    public static bool TryDate(string? value, out DateTimeOffset result) =>
        DateTimeOffset.TryParse(value?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out result);
}
