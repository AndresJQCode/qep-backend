namespace BuildingBlocks.Domain.Identification;

/// <summary>
/// Cómo se rotula un tipo de documento en los PDF (cotización, orden de compra, prefactura), indexado por el código de wire. Tiene que
/// coincidir con <c>companyDocumentPrefix</c> del frontend (<c>qep-frontend/src/components/company-document-types.ts</c>): si cambias
/// una, cambia la otra.
/// </summary>
public static class DocumentTypeLabels
{
    /// <summary>Null es una empresa anterior al tipo: siempre fue NIT. Un código que no conoces
    /// se imprime tal cual, para no esconder un tipo nuevo detrás de un rótulo inventado.</summary>
    public static string For(string? wire) => wire switch
    {
        null => "NIT",
        "NIT" => "NIT",
        "CC" => "CC",
        "CE" => "CE",
        "PASAPORTE" => "Pasaporte",
        "NIF" => "NIF",
        "NIE" => "NIE",
        "TAX_ID" => "Identificación tributaria",
        "CED_FIS" => "Cédula física",
        "DIMEX" => "DIMEX",
        "CED_JUR" => "Cédula jurídica",
        _ => wire,
    };
}
