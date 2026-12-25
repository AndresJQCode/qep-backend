namespace Modules.Wms.Application;

/// <summary>Copia de <c>ReportPaging</c>: el tamaño de página lo elige el cliente, así que sin tope un <c>pageSize</c> enorme se
/// traduce en traer el tenant entero. Se recorta en silencio y la respuesta lleva el tamaño real.</summary>
public static class WmsPaging
{
    public const int DefaultPageSize = 50;

    public const int MaxPageSize = 200;

    /// <summary>La última página cuyo desplazamiento (<c>(page - 1) * pageSize</c>) cabe en un <c>int</c> con el tamaño máximo. Una mayor
    /// se recorta a ésta: sin el tope el producto se desborda y la consulta sale con un desplazamiento negativo.</summary>
    public const int MaxPage = int.MaxValue / MaxPageSize;

    public static int NormalizePage(int page) => Math.Clamp(page, 1, MaxPage);

    public static int NormalizePageSize(int pageSize) => pageSize switch
    {
        < 1 => DefaultPageSize,
        > MaxPageSize => MaxPageSize,
        _ => pageSize,
    };
}
