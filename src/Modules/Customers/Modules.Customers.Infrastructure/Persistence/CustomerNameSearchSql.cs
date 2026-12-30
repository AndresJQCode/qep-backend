namespace Modules.Customers.Infrastructure.Persistence;

internal static class CustomerNameSearchSql
{
    /// <summary>
    /// La única copia en código de las expresiones de los índices; la migración <c>AddCustomerNameSearchIndexes</c> las repite
    /// literales y <c>TheSearchUsesBothFoldedIndexes</c> amarra que coincidan.
    /// </summary>
    public const string FoldedName = "customers.fold_accents(name)";

    public const string FoldedBusinessName = "customers.fold_accents(business_name)";

    // {0} es el tenant y {1} el texto ya recortado. Primero se quitan las tildes y después se escapa: unaccent convierte los
    // comodines de ancho completo en comodines de verdad, y si se escapara antes entrarían sin escapar.
    private const string Pattern =
        """'%' || replace(replace(replace(customers.fold_accents({1}), '\', '\\'), '%', '\%'), '_', '\_') || '%'""";

    // Un texto hecho sólo de marcas diacríticas queda vacío sin tildes: sin el <> '' el patrón sería '%%' y saldrían todos.
    public const string MatchingIds =
        $$"""
        SELECT id AS "Value" FROM customers.customers
        WHERE tenant_id = {0} AND customers.fold_accents({1}) <> ''
          AND ({{FoldedName}} ILIKE {{Pattern}} ESCAPE '\' OR {{FoldedBusinessName}} ILIKE {{Pattern}} ESCAPE '\')
        """;
}
