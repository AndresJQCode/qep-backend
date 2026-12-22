using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using Modules.Purchases.Domain;

namespace Modules.Purchases.Application;

/// <summary>
/// 409 <c>purchases.supplier_product.already_linked</c>: dos altas a la vez del mismo producto del proveedor y el índice único
/// decidió. La lanza <c>PurchasesUnitOfWork</c> (por nombre de índice); el handler del alta la atrapa ya fuera de la transacción,
/// relee el vínculo ganador y responde el mismo 409 con su <c>ownProduct</c>.
/// </summary>
public sealed class SupplierProductLinkConflictException(Exception innerException)
    : ResourceConflictException(
        PurchasesErrorCodes.SupplierProductAlreadyLinked,
        "The supplier product is already linked.",
        innerException);

/// <summary>
/// 409 <c>catalog.product.code_taken</c> con <c>errors["newProduct.code"]</c>: el código propio elegido ya lo usa una variante
/// propia u otro vínculo pendiente. Un 409 y no el 422 de Catalog (decisión del owner para este alta), con el mapa de campos que
/// el formulario sabe leer para marcar el input.
/// </summary>
public sealed class OwnCodeTakenException : ResourceConflictException, IHasFieldErrors
{
    public const string CodeField = "newProduct.code";

    public OwnCodeTakenException(Exception? innerException = null)
        : this(CodeField, innerException)
    {
    }

    /// <summary>
    /// Con el campo que marca el 409 (tarjeta 619): <c>split</c> lleva el índice del movimiento, <c>moves[1].newProduct.code</c>, para que
    /// el formulario marque el código de ese producto nuevo y no otro.
    /// </summary>
    public OwnCodeTakenException(string field, Exception? innerException = null)
        : base(PurchasesErrorCodes.OwnCodeTaken, "The chosen product code is already in use.", innerException) =>
        FieldErrors = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [field] = ["The chosen product code is already in use."],
        };

    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }
}

/// <summary>
/// 409 <c>purchases.supplier_product.already_linked</c>: el producto del proveedor ya tiene un vínculo en el tenant. Lleva el
/// <c>ownProduct</c> del vínculo ganador para que la pantalla lo muestre sin otra consulta (BFF): es el mismo cuerpo cuando el
/// vínculo ya estaba y cuando otra alta a la vez lo ganó en el índice único.
/// </summary>
public sealed class SupplierProductAlreadyLinkedException : ResourceConflictException, IHasProblemExtensions
{
    public SupplierProductAlreadyLinkedException(OwnProductDto ownProduct)
        : base(PurchasesErrorCodes.SupplierProductAlreadyLinked, "The supplier product is already linked.")
    {
        OwnProduct = ownProduct;
        ProblemExtensions = new Dictionary<string, object?> { ["ownProduct"] = ownProduct };
    }

    public OwnProductDto OwnProduct { get; }

    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; }
}
