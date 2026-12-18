namespace Modules.Catalog.Application;

/// <summary>
/// Los códigos de la importación de productos desde Excel (tarjeta 549). Los de archivo salen como <c>CatalogDomainException</c>:
/// 422 con su código y sin mapa <c>errors</c>. Los de <see cref="Row"/> viajan dentro de <c>errors[]</c> de la vista previa, uno por
/// fila y regla rota.
/// </summary>
public static class ProductImportErrorCodes
{
    public const string FileRequired = "catalog.import.file_required";
    public const string ExtensionInvalid = "catalog.import.extension_invalid";
    public const string TooLarge = "catalog.import.too_large";
    public const string Unreadable = "catalog.import.unreadable";
    public const string HeaderMismatch = "catalog.import.header_mismatch";
    public const string Empty = "catalog.import.empty";
    public const string TooManyRows = "catalog.import.too_many_rows";

    /// <summary>La confirmación volvió a analizar el archivo y alguna fila tiene error: nada se escribió.</summary>
    public const string RowsInvalid = "catalog.import.rows_invalid";

    /// <summary>Los códigos de fila. Los siete primeros son los de la tarjeta; el resto, los que el análisis agrega.</summary>
    public static class Row
    {
        public const string CodeRequired = "catalog.import.row.code_required";
        public const string NameRequired = "catalog.import.row.name_required";
        public const string VariantDuplicate = "catalog.import.row.variant_duplicate";
        public const string PriceInvalid = "catalog.import.row.price_invalid";
        public const string TaxRateNotFound = "catalog.import.row.tax_rate_not_found";
        public const string StatusInvalid = "catalog.import.row.status_invalid";
        public const string InventoryInvalid = "catalog.import.row.inventory_invalid";

        public const string CodeTooLong = "catalog.import.row.code_too_long";
        public const string NameTooLong = "catalog.import.row.name_too_long";
        public const string DescriptionTooLong = "catalog.import.row.description_too_long";
        public const string BarcodeTooLong = "catalog.import.row.barcode_too_long";
        public const string DiscountInvalid = "catalog.import.row.discount_invalid";
        public const string BarcodeDuplicate = "catalog.import.row.barcode_duplicate";
        public const string BarcodeTaken = "catalog.import.row.barcode_taken";
        public const string TaxRateAmbiguous = "catalog.import.row.tax_rate_ambiguous";
        public const string TaxRateNotVat = "catalog.import.row.tax_rate_not_vat";
        public const string PriceRequired = "catalog.import.row.price_required";
        public const string VariantNotSupported = "catalog.import.row.variant_not_supported";
        public const string ScaleNotFound = "catalog.import.row.scale_not_found";
        public const string ProductFieldsConflict = "catalog.import.row.product_fields_conflict";
        public const string ManagedExternally = "catalog.import.row.managed_externally";
        public const string Invalid = "catalog.import.row.invalid";

        /// <summary>Aviso, no error: no bloquea la importación.</summary>
        public const string InventoryIgnoredForService = "catalog.import.row.inventory_ignored_for_service";
    }
}
