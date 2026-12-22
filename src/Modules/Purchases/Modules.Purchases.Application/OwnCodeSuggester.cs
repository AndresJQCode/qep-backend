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
        var code = supplierCode.Trim();

        // Termina: los códigos en uso son finitos y cada lote trae candidatos nuevos.
        for (var first = 1; ; first += BatchSize)
        {
            var candidates = Enumerable.Range(first, BatchSize).Select(number => Candidate(code, number)).ToArray();
            var taken = await TakenAsync(tenantId, candidates, except: null, cancellationToken);
            if (candidates.FirstOrDefault(candidate => !taken.Contains(candidate)) is { } free)
            {
                return free;
            }
        }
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
