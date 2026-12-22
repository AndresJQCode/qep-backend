using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 617, CA-3 a CA-5 y CA-8: <c>POST /purchases/orders/draft-lines</c>. Las guardas corren en el orden del contrato y antes de abrir
/// la transacción; la línea sale del mismo <see cref="PurchaseOrderLineBuilder"/> del alta; con borrador suma o agrega, sin él crea uno.
/// </summary>
public sealed class AddDraftLineHandlerTests
{
    private static readonly Guid TenantId = PurchaseOrderTestData.TenantId;
    private static readonly Guid MemberId = PurchaseOrderTestData.MemberId;
    private static readonly Guid Wholesaler = PurchaseOrderTestData.SupplierTenantId;
    private static readonly DateTimeOffset Now = PurchaseOrderTestData.Now;

    private readonly FakeExecutionContext _context = new(TenantId, PurchasesPermissions.OrderManage);
    private readonly FakeSupplierLookup _suppliers = new();
    private readonly FakeCatalogLookup _catalog = new();
    private readonly FakeWholesaleCatalog _wholesale = new();
    private readonly FakeSupplierProductRepository _links = new();
    private readonly FakePurchaseOrderRepository _orders = new();
    private readonly FakePurchasesUnitOfWork _unitOfWork = new();
    private readonly FakePurchasesAudit _audit = new();
    private readonly Guid _supplierId = PurchaseOrderTestData.SupplierId;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private AddDraftLineHandler Handler(IExecutionContext? context = null, IMembershipDirectory? membership = null)
    {
        var executionContext = context ?? _context;
        return new AddDraftLineHandler(
            executionContext,
            membership ?? new FakeMembership(),
            new FakePurchasesClock(Now),
            _suppliers,
            _catalog,
            new SupplierOffersReader(_links, _suppliers, new SupplierProductCostReader(_wholesale), new FakeTenantDefaultCurrency()),
            new PurchaseOrderLineBuilder(_suppliers, _catalog, _wholesale),
            new PurchaseOrderCreator(executionContext, new FakePurchaseOrderNumbers(), _orders, _audit),
            _orders,
            _unitOfWork,
            _audit,
            new AddDraftLineValidator());
    }

    private Task<DraftLineDto> AddAsync(Guid variantId, decimal quantity = 3m, Guid? supplierId = null) =>
        Handler().HandleAsync(new AddDraftLineCommand(TenantId, supplierId ?? _supplierId, variantId, quantity), Ct);

    private PurchasesVariantRef OwnVariant(string code = "ELE-014") => _catalog.Add(code, "Cinta " + code, 19m);

    private PurchasesSupplierRef ExternalSupplier(string name = "Textiles Andinos") =>
        _suppliers.Add(_supplierId, name);

    private PurchasesSupplierRef LinkedSupplier(string name = "Mayorista Central") =>
        _suppliers.Add(_supplierId, name, linkedTenantId: Wholesaler);

    private SupplierProduct ExternalLink(PurchasesVariantRef variant, decimal cost = 12500m, string currency = "COP") =>
        _links.Seed(SupplierProduct.ForExternal(TenantId, _supplierId, variant.VariantId, "X-1", SupplierCost.From(cost, currency), Now));

    // El producto del mayorista (ACE-1: lista 11.900 con IVA del 19 % = 10.000 sin IVA) vinculado a la variante propia.
    private WholesaleCatalogItem LinkedItem(PurchasesVariantRef variant)
    {
        var item = _wholesale.Add("ACE-1", 12500m, 4.8m, 11900m, 19m);
        _links.Seed(SupplierProduct.LinkedTo(TenantId, _supplierId, item.VariantId, "ACE-1", variant.VariantId, Now));
        return item;
    }

    private PurchaseOrder SeedDraft(IReadOnlyList<PurchaseOrderLineDraft> lines, string currency = "COP", Guid? supplierTenantId = null) =>
        _orders.Seed(PurchaseOrder.Create(
            TenantId, "OC-0009", _supplierId, supplierTenantId, currency, null, lines, MemberId, Now.AddHours(-1),
            withPrices: true));

    private static PurchaseOrderLineDraft Line(Guid variantId, decimal quantity = 1m, decimal cost = 10m) =>
        new(variantId, "SKU-1", "Camiseta", quantity, cost, 19m);

    [Fact]
    public async Task WithoutADraftItCreatesOneAndAuditsIt()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant, 12500m);

        var result = await AddAsync(variant.VariantId, 3m);

        var order = Assert.Single(_orders.Orders);
        Assert.Equal(new DraftLineDto(order.Id.Value, "OC-0001", Created: true), result);
        Assert.Equal((PurchaseOrderStatus.Draft, "COP", MemberId), (order.Status, order.Currency, order.CreatedByMemberId));
        var line = Assert.Single(order.Lines);
        Assert.Equal((variant.VariantId, 3m, 12500m, "ELE-014"), (line.VariantId, line.Quantity, line.UnitCost, line.Code));
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(PurchasesAuditActions.Created, entry.Action);
        Assert.Equal((1, 1), (_unitOfWork.Transactions, _unitOfWork.Saves));
        Assert.Equal([(TenantId, MemberId, _supplierId, (Guid?)null, "COP")], _orders.DraftRequests);
    }

    [Fact]
    public async Task WithADraftItAddsTheLineAndAuditsTheUpdate()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant, 12500m);
        var other = Guid.CreateVersion7();
        var draft = SeedDraft([Line(other, quantity: 2m)]);
        var otherLineId = draft.Lines[0].Id;
        var version = draft.Version;

        var result = await AddAsync(variant.VariantId, 3m);

        Assert.Equal(new DraftLineDto(draft.Id.Value, "OC-0009", Created: false), result);
        Assert.Single(_orders.Orders);
        Assert.Equal(2, draft.Lines.Count);
        Assert.Equal(otherLineId, draft.Lines[0].Id);
        Assert.Equal((variant.VariantId, 3m, 12500m), (draft.Lines[1].VariantId, draft.Lines[1].Quantity, draft.Lines[1].UnitCost));
        Assert.Equal(version + 1, draft.Version);
        var entry = Assert.Single(_audit.Entries);
        Assert.Equal(PurchasesAuditActions.Updated, entry.Action);
        Assert.Equal(["lines"], entry.ChangedFields);
    }

    [Fact]
    public async Task TheSameProductAddsItsQuantity()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant, 12500m);
        var draft = SeedDraft([Line(variant.VariantId, quantity: 2m, cost: 999m)]);

        await AddAsync(variant.VariantId, 3m);

        var line = Assert.Single(draft.Lines);
        // Suma la cantidad y no vuelve a preciar: la línea conserva el costo que tenía, aunque el del vínculo haya cambiado.
        Assert.Equal((5m, 999m), (line.Quantity, line.UnitCost));
    }

    [Fact]
    public async Task AWholesalerLineCarriesItsOwnVariantAndListPrice()
    {
        LinkedSupplier();
        var variant = OwnVariant();
        var item = LinkedItem(variant);

        var result = await AddAsync(variant.VariantId, 4m);

        var order = Assert.Single(_orders.Orders);
        Assert.True(result.Created);
        Assert.Equal((Wholesaler, _wholesale.Currency), (order.SupplierTenantId, order.Currency));
        var line = Assert.Single(order.Lines);
        // La línea es la del mayorista (su variante, su código, su lista); la variante propia se resuelve al confirmar.
        Assert.Equal((null, item.VariantId, "ACE-1", 4m, 10000m), (line.VariantId, line.SupplierVariantId, line.Code, line.Quantity, line.UnitCost));
        Assert.Equal(11900m, line.ListUnitPrice);
        Assert.Equal([(TenantId, MemberId, _supplierId, (Guid?)Wholesaler, _wholesale.Currency)], _orders.DraftRequests);
    }

    [Fact]
    public async Task AnExternalLineCarriesTheCostAndCurrencyOfTheLink()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant, 5m, "USD");

        await AddAsync(variant.VariantId, 1m);

        var order = Assert.Single(_orders.Orders);
        Assert.Equal("USD", order.Currency);
        Assert.Equal(5m, Assert.Single(order.Lines).UnitCost);
    }

    // El contrato fija el orden: 403, 422 de forma, 403 de membresía, 404 del proveedor, 422 inactivo, 422 variante, 404 vínculo, 422
    // costo, y los del catálogo del mayorista. Todos antes de abrir la transacción, así que un rechazo nunca gasta un número.
    [Fact]
    public async Task TheGuardsRunInTheContractOrder()
    {
        var variant = OwnVariant();
        var command = new AddDraftLineCommand(TenantId, _supplierId, variant.VariantId, 3m);

        // 1. Otro tenant o sin permiso: 403 aunque el cuerpo sea inválido.
        var otherTenant = new FakeExecutionContext(Guid.CreateVersion7(), PurchasesPermissions.OrderManage);
        await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(otherTenant).HandleAsync(new AddDraftLineCommand(TenantId, Guid.Empty, Guid.Empty, 0m), Ct));
        var reader = new FakeExecutionContext(TenantId, PurchasesPermissions.OrderRead);
        await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler(reader).HandleAsync(command, Ct));

        // 2. La forma del cuerpo, antes de mirar la membresía o el proveedor.
        foreach (var invalid in new[]
        {
            command with { SupplierId = Guid.Empty },
            command with { VariantId = Guid.Empty },
            command with { Quantity = 0m },
            command with { Quantity = -1m },
            command with { Quantity = 100_000_000m },
            command with { Quantity = 1.005m },
        })
        {
            await Assert.ThrowsAsync<ValidationException>(() =>
                Handler(membership: new NoMembership()).HandleAsync(invalid, Ct));
        }

        // 3. Sin membresía activa: 403 antes de buscar el proveedor (que además no existe).
        var denied = await Assert.ThrowsAsync<RequestForbiddenException>(() =>
            Handler(membership: new NoMembership()).HandleAsync(command, Ct));
        Assert.Equal("authorization.denied", denied.Code);

        // 4. El proveedor no es del tenant.
        var notFound = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Handler().HandleAsync(command, Ct));
        Assert.Equal("suppliers.supplier.not_found", notFound.Code);

        // 5. Inactivo: antes de mirar la variante y el vínculo (que tampoco hay).
        _suppliers.Add(_supplierId, "Textiles Andinos", isActive: false);
        var inactive = await Assert.ThrowsAsync<PurchasesDomainException>(() => Handler().HandleAsync(command, Ct));
        Assert.Equal(PurchasesErrorCodes.SupplierInactive, inactive.Code);

        // 6. La variante propia no existe.
        _suppliers.Add(_supplierId, "Textiles Andinos");
        var missingVariant = await Assert.ThrowsAsync<PurchasesDomainException>(() =>
            Handler().HandleAsync(command with { VariantId = Guid.CreateVersion7() }, Ct));
        Assert.Equal(PurchasesErrorCodes.LineNotInCatalog, missingVariant.Code);

        // 7. El proveedor no tiene vínculo con la variante.
        var noLink = await Assert.ThrowsAsync<ResourceNotFoundException>(() => Handler().HandleAsync(command, Ct));
        Assert.Equal(PurchasesErrorCodes.SupplierProductNotFound, noLink.Code);

        // 8. Un externo sin costo guardado.
        ExternalLink(variant).Edit("X-1", null, Now.AddMinutes(1));
        var noCost = await Assert.ThrowsAsync<ValidationException>(() => Handler().HandleAsync(command, Ct));
        Assert.Equal("VariantId", Assert.Single(noCost.Errors).PropertyName);

        // 9. Los del catálogo del mayorista: relación inactiva (403) y producto que no ve (422).
        _links.Links.Clear();
        _suppliers.Add(_supplierId, "Mayorista Central", linkedTenantId: Wholesaler);
        var item = LinkedItem(variant);
        _wholesale.Forbidden = true;
        var relationship = await Assert.ThrowsAsync<RequestForbiddenException>(() => Handler().HandleAsync(command, Ct));
        Assert.Equal(PurchasesErrorCodes.RelationshipInactive, relationship.Code);
        _wholesale.Forbidden = false;
        _wholesale.Items.Remove(item.VariantId);
        var hidden = await Assert.ThrowsAsync<PurchasesDomainException>(() => Handler().HandleAsync(command, Ct));
        Assert.Equal(PurchasesErrorCodes.ProductNotVisible, hidden.Code);

        // Ninguno abrió transacción, buscó borrador, creó una orden ni auditó.
        Assert.Equal((0, 0), (_unitOfWork.Transactions, _unitOfWork.Saves));
        Assert.Empty(_orders.DraftRequests);
        Assert.Empty(_orders.Orders);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AnUnlinkedSupplierWithoutCostIsAFieldErrorOnVariantId()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant).Edit("X-1", null, Now.AddMinutes(1));

        var error = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(variant.VariantId));

        var failure = Assert.Single(error.Errors);
        Assert.Equal("VariantId", failure.PropertyName);
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    // D-10: un vínculo externo cuyo proveedor hoy es mayorista muestra su costo guardado, pero no se pide por su catálogo.
    [Fact]
    public async Task AnExternalLinkOfAWholesalerIsNotVisible()
    {
        LinkedSupplier();
        var variant = OwnVariant();
        ExternalLink(variant, 12500m);

        var error = await Assert.ThrowsAsync<PurchasesDomainException>(() => AddAsync(variant.VariantId));

        Assert.Equal(PurchasesErrorCodes.ProductNotVisible, error.Code);
        Assert.Equal(0, _unitOfWork.Transactions);
    }

    [Fact]
    public async Task AQuantityThatDoesNotFitIsAFieldError()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant);
        var draft = SeedDraft([Line(variant.VariantId, quantity: 99_999_999m)]);
        var version = draft.Version;

        var error = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(variant.VariantId, 2m));

        Assert.Equal("Quantity", Assert.Single(error.Errors).PropertyName);
        // Nada cambió: la transacción no se confirmó.
        Assert.Equal((99_999_999m, version), (draft.Lines[0].Quantity, draft.Version));
        Assert.Equal(0, _unitOfWork.Saves);
        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task AFullDraftIsAFieldError()
    {
        ExternalSupplier();
        var variant = OwnVariant();
        ExternalLink(variant);
        var others = Enumerable.Range(0, PurchaseOrder.MaxLines).Select(_ => Line(Guid.CreateVersion7())).ToList();
        var full = SeedDraft(others);

        var error = await Assert.ThrowsAsync<ValidationException>(() => AddAsync(variant.VariantId));

        Assert.Equal("VariantId", Assert.Single(error.Errors).PropertyName);
        Assert.Equal((PurchaseOrder.MaxLines, 0), (full.Lines.Count, _unitOfWork.Saves));

        // Con el producto ya adentro sí suma: no agrega una línea.
        _orders.Orders.Clear();
        var withProduct = SeedDraft([.. others.Take(PurchaseOrder.MaxLines - 1), Line(variant.VariantId, quantity: 2m)]);
        var result = await AddAsync(variant.VariantId, 3m);

        Assert.False(result.Created);
        Assert.Equal(PurchaseOrder.MaxLines, withProduct.Lines.Count);
        Assert.Equal(5m, withProduct.Lines[^1].Quantity);
    }

    private sealed class NoMembership : IMembershipDirectory
    {
        public Task<IReadOnlyCollection<string>?> FindActiveRolesAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>?>(null);

        public Task<Guid?> FindActiveMembershipIdAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<Guid?>(null);

        public Task<IReadOnlyList<Guid>> ListMembershipIdsByUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);
    }
}
