using BuildingBlocks.Domain;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// Crea el producto propio de un vínculo y <b>traduce en un solo lugar</b> el código que otra persona tomó entre la consulta y el alta
/// (tarjeta 686): Catalog responde <c>catalog.product.code_taken</c> (un <see cref="DomainException"/>, 422) y acá es el 409 del campo
/// que marca el formulario (<see cref="OwnCodeTakenException"/>). Vincular una línea lo marca en <c>newProduct.code</c>;
/// <c>split</c>, en <c>moves[i].newProduct.code</c>. Cualquier otra excepción pasa tal cual.
/// <para>No es el reintento de <c>WholesaleOrderEventApplier</c> (que atrapa el mismo código para buscar uno libre) ni la traducción de
/// <c>PurchasesUnitOfWork</c> (la violación de un índice de Compras, que va en Infrastructure): ninguno traduce esto.</para>
/// </summary>
internal static class OwnProductCreation
{
    public static async Task<PurchasesCatalogEntry> CreateAsync(
        IPurchasesCatalogWriter catalogWriter, PurchasesCatalogDraft draft, string codeField, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalogWriter);
        try
        {
            return await catalogWriter.CreateVariantAsync(draft, cancellationToken);
        }
        catch (DomainException exception) when (exception.Code == PurchasesErrorCodes.OwnCodeTaken)
        {
            throw new OwnCodeTakenException(codeField, exception);
        }
    }
}
