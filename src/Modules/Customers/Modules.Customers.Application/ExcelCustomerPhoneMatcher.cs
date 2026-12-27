using Modules.Customers.Domain;

namespace Modules.Customers.Application;

/// <summary>A quién apunta una fila sin CUC por su teléfono. Sin <see cref="TargetId"/>, el número es de varios clientes.</summary>
public sealed record ExcelRowPhoneMatch(string PhoneE164, CustomerId? TargetId)
{
    public bool IsAmbiguous => TargetId is null;
}

/// <summary>
/// Tarjeta 846: reconoce por su teléfono al cliente de una fila sin CUC. Pura, como
/// <see cref="ExcelCustomerRowDeduplicator"/>: corre antes de validar las filas porque de su respuesta depende qué reglas se le
/// aplican a cada una. La llave de los dos resultados es el número de fila; una fila sin entrada en <see cref="Match"/> crea
/// un cliente, como siempre.
/// </summary>
public static class ExcelCustomerPhoneMatcher
{
    /// <summary>
    /// El teléfono E.164 de cada fila que participa. Mismo normalizador y mismo país con que el alta por Excel llena
    /// <c>phone_e164</c>. Una fila con la celda Cuc llena (aunque el valor no sirva) o con un teléfono que no se puede
    /// normalizar no participa.
    /// </summary>
    public static IReadOnlyDictionary<int, string> PhonesByRow(
        IReadOnlyList<ExcelCustomerRow> rows, IPhoneNumberNormalizer phoneNormalizer)
    {
        var phones = new Dictionary<int, string>();
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.Cuc)
                && phoneNormalizer.ToE164(row.Phone, Customer.ColombiaCountryCode) is { } phone)
            {
                phones[row.RowNumber] = phone;
            }
        }

        return phones;
    }

    /// <summary>
    /// Sin dueños la fila no tiene entrada; con varios es ambigua, traiga o no documento; con uno apunta a él, salvo que la
    /// fila traiga un documento distinto del que tiene guardado (es otra persona). Se compara sólo contra lo guardado: lo que
    /// las filas anteriores del archivo le escriben lo mira el handler, que sabe cuáles se van a escribir.
    /// </summary>
    public static IReadOnlyDictionary<int, ExcelRowPhoneMatch> Match(
        IReadOnlyList<ExcelCustomerRow> rows,
        IReadOnlyDictionary<int, string> phonesByRow,
        IReadOnlyDictionary<string, IReadOnlyList<CustomerPhoneOwner>> ownersByPhone)
    {
        var matches = new Dictionary<int, ExcelRowPhoneMatch>();
        foreach (var row in rows)
        {
            if (!phonesByRow.TryGetValue(row.RowNumber, out var phone)
                || !ownersByPhone.TryGetValue(phone, out var owners)
                || owners.Count == 0)
            {
                continue;
            }

            if (owners.Count > 1)
            {
                matches[row.RowNumber] = new ExcelRowPhoneMatch(phone, null);
                continue;
            }

            var owner = owners[0];
            if (DocumentOf(row) is { } document
                && owner is { IdentificationType: { } type, IdentificationNumber: { } number }
                && !SameDocument((type.ToWireValue(), number), document))
            {
                continue;
            }

            matches[row.RowNumber] = new ExcelRowPhoneMatch(phone, owner.Id);
        }

        return matches;
    }

    // Medio par no es un documento: la fila coincide y falla después con el error de siempre.
    private static (string Type, string Number)? DocumentOf(ExcelCustomerRow row) =>
        !string.IsNullOrWhiteSpace(row.IdentificationType) && !string.IsNullOrWhiteSpace(row.IdentificationNumber)
            ? (row.IdentificationType.Trim(), row.IdentificationNumber)
            : null;

    // El tipo se compara como texto porque aquí la fila todavía no está validada.
    internal static bool SameDocument((string Type, string Number) left, (string Type, string Number) right) =>
        string.Equals(left.Type, right.Type, StringComparison.OrdinalIgnoreCase)
        && CustomerIdentificationNumbers.Normalize(left.Number) == CustomerIdentificationNumbers.Normalize(right.Number);
}
