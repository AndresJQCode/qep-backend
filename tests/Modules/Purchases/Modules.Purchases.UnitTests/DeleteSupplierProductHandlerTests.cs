using BuildingBlocks.Application;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 615, CA-5 y CA-7: quitar un vínculo no toca stock ni órdenes (las líneas guardan su propia variante) y tampoco promueve a
/// otro preferido. Un pendiente y un huérfano sí se pueden quitar. Orden de las guardas: 403, 404, 412.
/// </summary>
public sealed class DeleteSupplierProductHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly Guid _variantId = Guid.CreateVersion7();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DeleteSupplierProductHandler Handler(Guid? activeTenant = null, params string[] permissions) => new(
        new FakeExecutionContext(activeTenant ?? TenantId, permissions.Length == 0 ? [PurchasesPermissions.OrderManage] : permissions),
        new FakePurchasesClock(Now.AddHours(1)),
        _links,
        _unitOfWork,
        _audit);

    private SupplierProduct Seed(Guid? variant = null) =>
        _links.Seed(SupplierProduct.ForExternal(TenantId, Guid.CreateVersion7(), variant ?? _variantId, "TA-10", SupplierCost.From(12500m, "COP"), Now));

    [Fact]
    public async Task RemovingALinkDeletesOnlyThatLinkAndAudits()
    {
        var link = Seed();
        var other = Seed();

        var deleted = await Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, link.Id.Value, link.Version), Ct);

        Assert.True(deleted);
        Assert.Equal([other], _links.Links);
        Assert.Equal(1, _unitOfWork.Saves);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal((TenantId, PurchasesAuditActions.SupplierProductDeleted, 0), (entry.TenantId, entry.Action, entry.ChangedFields.Count));
    }

    // Quitar el preferido no promueve a otro: «como máximo uno», y el siguiente lo elige una persona.
    [Fact]
    public async Task RemovingThePreferredDoesNotPromoteAnotherOne()
    {
        var preferred = Seed();
        preferred.SetPreferred(true, Now);
        var other = Seed();

        await Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, preferred.Id.Value, preferred.Version), Ct);

        Assert.False(other.IsPreferred);
        Assert.Equal(1L, other.Version);
    }

    [Fact]
    public async Task APendingOrOrphanLinkCanBeRemoved()
    {
        var pending = _links.Seed(SupplierProduct.ForNewProduct(TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "001", "Guante", "G-1", Now));
        var orphan = _links.Seed(SupplierProduct.LinkedTo(TenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), "002", Guid.CreateVersion7(), Now));

        await Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, pending.Id.Value, pending.Version), Ct);
        await Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, orphan.Id.Value, orphan.Version), Ct);

        Assert.Empty(_links.Links);
        Assert.Equal(2, _audit.Entries.Count);
    }

    [Fact]
    public async Task TheGuardsComeInOrderForbiddenNotFoundStale()
    {
        var link = Seed();

        var forbidden = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(activeTenant: Guid.CreateVersion7()).HandleAsync(new DeleteSupplierProductCommand(TenantId, link.Id.Value, 1), Ct));
        var reader = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(permissions: PurchasesPermissions.OrderRead).HandleAsync(new DeleteSupplierProductCommand(TenantId, link.Id.Value, 1), Ct));
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, Guid.CreateVersion7(), 99), Ct));
        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, link.Id.Value, 99), Ct));

        Assert.Equal("authorization.denied", forbidden.Code);
        Assert.Equal("authorization.denied", reader.Code);
        Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, notFound.Code);
        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal([link], _links.Links);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    // Tarjeta 680, CA-5: el DELETE se turna con quien decide el preferido de la variante. Mientras espera el candado, otra petición puede
    // haber cambiado o quitado el vínculo: se responde con lo que hay al volver a leerlo, no con lo que se vio antes de esperar.
    [Fact]
    public async Task ALinkThatChangedWhileWaitingIsStale()
    {
        var link = Seed();
        _links.AfterVariantLock = _ => link.LinkTo(Guid.CreateVersion7(), Now);

        var stale = await Assert.ThrowsAsync<RequestConcurrencyException>(() =>
            Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, link.Id.Value, 1), Ct));

        Assert.Equal("concurrency.conflict", stale.Code);
        Assert.Equal([link], _links.Links);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task ALinkRemovedWhileWaitingIs404()
    {
        var link = Seed();
        _links.AfterVariantLock = _ => _links.Links.Remove(link);

        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, link.Id.Value, 1), Ct));

        Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, notFound.Code);
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task ALinkOfAnotherTenantIs404()
    {
        var foreign = _links.Seed(SupplierProduct.ForExternal(
            Guid.CreateVersion7(), Guid.CreateVersion7(), _variantId, "X", SupplierCost.From(100m, "COP"), Now));

        await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            Handler().HandleAsync(new DeleteSupplierProductCommand(TenantId, foreign.Id.Value, 1), Ct));

        Assert.Equal([foreign], _links.Links);
    }
}
