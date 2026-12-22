using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// El primer código propio libre para un producto nuevo (tarjeta 611, CA-4): el del proveedor si está libre; si no, ese mismo con
/// sufijo (<c>001-2</c>, <c>001-3</c>…), recortando la base para no pasar de
/// <see cref="SupplierProduct.NewProductCodeMaxLength"/>. Libre = no lo usa una variante propia ni otro vínculo pendiente del
/// tenant. Sólo sugiere: nunca elige por el comprador ni reutiliza una variante que ya tenga el código.
/// </summary>
public sealed class OwnCodeSuggester(IPurchasesCatalogLookup catalog, ISupplierProductRepository supplierProducts)
{
    // Candidatos por consulta: dos lecturas por lote, no dos por candidato.
    private const int BatchSize = 20;

    public async Task<string> SuggestAsync(Guid tenantId, string supplierCode, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(supplierCode);
        return (await SuggestManyAsync(tenantId, [supplierCode], cancellationToken))[0];
    }

    /// <summary>
    /// Un código libre por cada código del proveedor, en el mismo orden y <b>sin repetir ninguno</b> entre ellos (tarjeta 619): dos
    /// orígenes con <c>001</c> reciben <c>001-2</c> y <c>001-3</c>, no el mismo. Una consulta de códigos en uso por ronda de
    /// candidatos para todos los códigos a la vez, no una por código ni por candidato.
    /// </summary>
    public async Task<IReadOnlyList<string>> SuggestManyAsync(
        Guid tenantId, IReadOnlyList<string> supplierCodes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(supplierCodes);
        var codes = supplierCodes.Select(supplierCode =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(supplierCode);
            return supplierCode.Trim();
        }).ToArray();
        var suggestions = new string?[codes.Length];
        var firstNumbers = Enumerable.Repeat(1, codes.Length).ToArray();
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var unresolved = Enumerable.Range(0, codes.Length).ToList();

        // Termina: los códigos en uso son finitos y cada ronda trae candidatos nuevos.
        while (unresolved.Count > 0)
        {
            var candidates = unresolved.ToDictionary(
                index => index,
                index => Enumerable.Range(firstNumbers[index], BatchSize).Select(number => Candidate(codes[index], number)).ToArray());
            var taken = await TakenAsync(
                tenantId, [.. candidates.Values.SelectMany(values => values).Distinct(StringComparer.Ordinal)], except: null, cancellationToken);
            foreach (var index in unresolved.ToArray())
            {
                if (candidates[index].FirstOrDefault(candidate => !taken.Contains(candidate) && !assigned.Contains(candidate)) is { } free)
                {
                    suggestions[index] = free;
                    assigned.Add(free);
                    unresolved.Remove(index);
                }
                else
                {
                    firstNumbers[index] += BatchSize;
                }
            }
        }

        return [.. suggestions.Select(suggestion => suggestion!)];
    }

    /// <summary>
    /// Cuáles de esos códigos ya usa una variante propia o un vínculo pendiente del tenant. El código que eligió <paramref name="except"/>
    /// (el vínculo pendiente que se está completando, tarjeta 628) no cuenta como ocupado por los pendientes: es el que se va a crear.
    /// Una variante propia que ya lo usa sí lo ocupa.
    /// </summary>
    public async Task<IReadOnlySet<string>> TakenAsync(
        Guid tenantId, IReadOnlyCollection<string> codes, SupplierProduct? except, CancellationToken cancellationToken)
    {
        var inCatalog = await catalog.FindExistingCodesAsync(tenantId, codes, cancellationToken);
        var pending = await supplierProducts.FindPendingCodesAsync(tenantId, codes, cancellationToken);
        var ownChoice = except is { IsPending: true } ? except.NewProductCode : null;
        return inCatalog
            .Union(pending.Where(code => !string.Equals(code, ownChoice, StringComparison.Ordinal)))
            .ToHashSet(StringComparer.Ordinal);
    }

    // El primero es el código tal cual; el n-ésimo, con «-n». La base se recorta para que el sufijo quepa.
    private static string Candidate(string code, int number)
    {
        var suffix = number == 1 ? string.Empty : $"-{number}";
        var room = SupplierProduct.NewProductCodeMaxLength - suffix.Length;
        return (code.Length > room ? code[..room] : code) + suffix;
    }
}
