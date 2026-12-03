namespace Modules.Suppliers.Domain;

/// <summary>
/// Los tipos de documento que el producto acepta para un proveedor. Mismo catálogo cerrado que
/// el de clientes, copiado a propósito: son dos módulos, y compartirlo los acoplaría por un enum.
/// Viajan al contrato HTTP como NIT, CC, CE, PASAPORTE, NIF, NIE, TAX_ID, CED_FIS, DIMEX y CED_JUR; la traducción vive en
/// <see cref="IdentificationTypeParser"/>.
/// Son los diez porque un mayorista puede ser de cualquier país: el proveedor vinculado nace del
/// documento de su empresa facturadora, y uno de España (NIF), de Costa Rica (CED_JUR) o de otro país (TAX_ID) tiene que poder invitar distribuidores.
/// Qué país acepta cuáles lo decide <c>Supplier</c> con <c>DocumentTypesByCountry</c> (spec 2026-11-28), salvo para un
/// vinculado y para un par guardado que no cambia.
/// </summary>
public enum IdentificationType
{
    Nit,
    Cc,
    Ce,
    Pasaporte,
    Nif,
    Nie,
    TaxId,
    CedFis,
    Dimex,
    CedJur
}

public static class IdentificationTypeParser
{
    private static readonly Dictionary<string, IdentificationType> ByWireValue =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["NIT"] = IdentificationType.Nit,
            ["CC"] = IdentificationType.Cc,
            ["CE"] = IdentificationType.Ce,
            ["PASAPORTE"] = IdentificationType.Pasaporte,
            ["NIF"] = IdentificationType.Nif,
            ["NIE"] = IdentificationType.Nie,
            ["TAX_ID"] = IdentificationType.TaxId,
            ["CED_FIS"] = IdentificationType.CedFis,
            ["DIMEX"] = IdentificationType.Dimex,
            ["CED_JUR"] = IdentificationType.CedJur
        };

    /// <summary>La cadena que viaja en el JSON, en mayúsculas.</summary>
    public static string ToWire(this IdentificationType type) => type switch
    {
        IdentificationType.Nit => "NIT",
        IdentificationType.Cc => "CC",
        IdentificationType.Ce => "CE",
        IdentificationType.Pasaporte => "PASAPORTE",
        IdentificationType.Nif => "NIF",
        IdentificationType.Nie => "NIE",
        IdentificationType.TaxId => "TAX_ID",
        IdentificationType.CedFis => "CED_FIS",
        IdentificationType.Dimex => "DIMEX",
        IdentificationType.CedJur => "CED_JUR",
        _ => throw InvalidType()
    };

    /// <summary>
    /// Un valor que no se reconoce **falla**, no cae en un default: elegir NIT en silencio le
    /// cambia el documento al proveedor sin que nadie se entere.
    /// </summary>
    public static IdentificationType Parse(string? value) =>
        value is not null && ByWireValue.TryGetValue(value.Trim(), out var type)
            ? type
            : throw InvalidType();

    public static IReadOnlyCollection<string> SupportedWireValues => ByWireValue.Keys;

    private static SuppliersDomainException InvalidType() => new(
        "suppliers.supplier.identification_type_invalid",
        "The identification type must be one of NIT, CC, CE, PASAPORTE, NIF, NIE, TAX_ID, CED_FIS, DIMEX or CED_JUR.");
}
