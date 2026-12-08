using BuildingBlocks.Application;

namespace Modules.Suppliers.Application;

/// <summary>Spec 2026-12-08: los 409 del borrado de un proveedor.</summary>
internal static class SupplierConflicts
{
    public static ResourceConflictException InUse() => new(
        "suppliers.supplier.in_use",
        "El proveedor tiene órdenes de compra: no se puede eliminar. Puedes inactivarlo.");

    public static ResourceConflictException Linked() => new(
        "suppliers.supplier.linked",
        "El proveedor está vinculado a un mayorista: no se puede eliminar.");
}
