namespace BuildingBlocks.Domain.Identification;

/// <summary>
/// Catálogo compartido de tipos de documento por país. Es la misma tabla que
/// <c>CompanyDocumentTypes.AllowedFor</c> de Companies; el test de paridad vive en
/// <c>Modules.Companies.UnitTests</c> y las ata. Los códigos son los del wire.
/// </summary>
public static class DocumentTypesByCountry
{
    private static readonly string[] Colombia = ["NIT", "CC", "CE", "PASAPORTE"];
    private static readonly string[] Spain = ["NIF", "NIE", "PASAPORTE"];
    private static readonly string[] CostaRica = [CedFis, Dimex, CedJur, "PASAPORTE"];
    private static readonly string[] Other = ["TAX_ID", "PASAPORTE"];

    /// <summary>Código ISO de Costa Rica, el país de los tres documentos propios (spec 2026-11-28).</summary>
    public const string CostaRicaCountryCode = "CR";

    /// <summary>Cédula física, de los ciudadanos costarricenses (9 dígitos). Código corto: el POS guarda hasta 10 caracteres.</summary>
    public const string CedFis = "CED_FIS";

    /// <summary>DIMEX, de los residentes extranjeros en Costa Rica (11 o 12 dígitos).</summary>
    public const string Dimex = "DIMEX";

    /// <summary>Cédula jurídica, de las personas jurídicas de Costa Rica (10 dígitos): lo que el NIT es en Colombia.</summary>
    public const string CedJur = "CED_JUR";

    /// <summary>Los diez códigos, en orden estable.</summary>
    public static IReadOnlyList<string> All { get; } =
        ["NIT", "CC", "CE", "PASAPORTE", "NIF", "NIE", "TAX_ID", CedFis, Dimex, CedJur];

    /// <summary>
    /// Códigos permitidos para el país, en orden fijo (es una lista: la plantilla de importación
    /// la muestra como desplegable). El país se recorta y se pasa a mayúsculas.
    /// </summary>
    public static IReadOnlyList<string> AllowedFor(string country) =>
        country.Trim().ToUpperInvariant() switch
        {
            "CO" => Colombia,
            "ES" => Spain,
            CostaRicaCountryCode => CostaRica,
            _ => Other,
        };

    /// <summary>Si el código es uno de los diez, sin importar mayúsculas ni espacios.</summary>
    public static bool IsKnown(string? type) =>
        type is not null && All.Contains(type.Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Si el código es válido para el país.</summary>
    public static bool IsAllowed(string? type, string country) =>
        type is not null && AllowedFor(country).Contains(type.Trim(), StringComparer.OrdinalIgnoreCase);
}
