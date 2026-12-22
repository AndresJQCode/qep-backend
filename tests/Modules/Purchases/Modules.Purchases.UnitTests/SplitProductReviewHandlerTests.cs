using BuildingBlocks.Application;
using FluentValidation;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;

namespace Modules.Purchases.UnitTests;

/// <summary>
/// Tarjeta 619, CA-3, CA-4, CA-5 y CA-7: <c>split</c> («son distintos») vincula cada origen nombrado con su producto, existente o nuevo,
/// en un solo guardado, y corrige las líneas de las órdenes confirmadas cuya recepción no ha empezado. Lo que no se nombra se queda con
/// el producto revisado. Todo o nada: ningún producto queda creado si algo falla.
/// </summary>
public sealed class SplitProductReviewHandlerTests
{
    private readonly ProductReviewFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SplitProductReviewHandler Handler(Guid? tenantId = null, params string[] permissions)
    {
        var context = _fixture.Context(tenantId, permissions);
        return new SplitProductReviewHandler(context, new SplitProductReviewValidator(), _fixture.Resolver(context));
    }

    private Task<bool> RunAsync(Guid variantId, IReadOnlyList<ProductReviewMove>? moves, Guid? tenantId = null, params string[] permissions) =>
        Handler(tenantId, permissions).HandleAsync(new SplitProductReviewCommand(_fixture.TenantId, variantId, moves), Ct);

    private UnlinkedSource PendingSource(
        PurchasesVariantRef product, string code = "001", int days = 0, bool created = false, decimal cost = 100m, string currency = "COP") =>
        _fixture.PendingSource(product, code, days, created, cost, currency);

    private static ProductReviewMove MoveTo(UnlinkedSource source, Guid variantId) =>
        new(source.SupplierId, source.SupplierVariantId, variantId, null);

    private static ProductReviewMove MoveToNew(UnlinkedSource source, string name, string code) =>
        new(source.SupplierId, source.SupplierVariantId, null, new NewSupplierProductRequest(name, code));

    private static IReadOnlyList<string> KeysOf(ValidationException exception) =>
        [.. exception.Errors.Select(error => error.PropertyName).Order(StringComparer.Ordinal)];

    // Una orden vinculada confirmada de ese proveedor con una línea de ese origen en ese producto (la que llegó por código).
    private PurchaseOrder ConfirmedOrderWith(Guid variantId, Guid supplierVariantId, Guid supplierId)
    {
        var order = PurchaseOrder.Create(
            _fixture.TenantId,
            "OC-0007",
            supplierId,
            PurchaseOrderTestData.SupplierTenantId,
            "COP",
            null,
            [new PurchaseOrderLineDraft(
                null, "SKU-1", "Camiseta", 2m, 10000m, 19m, new LinkedLinePrice(supplierVariantId, 12500m, 4.8m, 11900m))],
            PurchaseOrderTestData.MemberId,
            _fixture.Now);
        order.SendToWholesaler(
            PurchaseOrderTestData.LinkedOrderId, "PED-0042", PurchaseOrderTestData.SnapshotOf(order), PurchaseOrderTestData.MemberId, _fixture.Now);
        order.ApplyWholesalerApproval([PurchaseOrderTestData.FinalOf(order.Lines[0])], _fixture.Now);
        Assert.True(order.LinkLineToCatalog(order.Lines[0].Id, variantId, created: false));
        return _fixture.Orders.Seed(order);
    }

    [Fact]
    public async Task EachSourceGoesToItsProductAndTheRestStays()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var existing = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        var stays = PendingSource(product, created: true);
        var toExisting = PendingSource(product, days: 1);
        var toNew = PendingSource(product, days: 2, cost: 250m, currency: "USD");

        await RunAsync(product.VariantId, [MoveTo(toExisting, existing.VariantId), MoveToNew(toNew, " Guante nitrilo L ", " 001-2 ")]);

        var byVariant = _fixture.Links.Links.ToDictionary(link => link.SupplierVariantId!.Value);
        Assert.Equal(3, byVariant.Count);
        Assert.Equal(product.VariantId, byVariant[stays.SupplierVariantId].VariantId);
        Assert.Equal(existing.VariantId, byVariant[toExisting.SupplierVariantId].VariantId);
        var created = Assert.Single(_fixture.Writer.Existing).Value;
        Assert.Equal(created, byVariant[toNew.SupplierVariantId].VariantId);
        // El producto nuevo nace con el código y el nombre pedidos (sin espacios) y el costo y la moneda de la compra de su origen.
        Assert.Equal(("001-2", "Guante nitrilo L", "USD", (decimal?)250m), Assert.Single(_fixture.Writer.CreateCalls));
        // Cada producto con su primer vínculo lo tiene como preferido.
        Assert.All(_fixture.Links.Links, link => Assert.True(link.IsPreferred));
        Assert.Equal(3, _fixture.Audit.Entries.Count(entry => entry.Action == PurchasesAuditActions.SupplierProductLinked));
        Assert.Contains(_fixture.Audit.Entries, entry => entry.ChangedFields.Contains("newProduct"));
    }

    [Fact]
    public async Task ConfirmedOrdersNotYetReceivedAreCorrectedAndAudited()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var staysSource = PendingSource(product, created: true);
        var moved = PendingSource(product, days: 1);
        // Dos órdenes con el mismo origen en el mismo producto: una confirmada y otra ya recibida.
        var confirmed = ConfirmedOrderWith(product.VariantId, moved.SupplierVariantId, moved.SupplierId);
        var received = ConfirmedOrderWith(product.VariantId, moved.SupplierVariantId, moved.SupplierId);
        received.Receive(PurchaseOrderTestData.MemberId, _fixture.Now.AddHours(1));
        var (version, receivedVersion) = (confirmed.Version, received.Version);

        await RunAsync(product.VariantId, [MoveToNew(moved, "Guante nitrilo L", "001-2")]);

        var created = Assert.Single(_fixture.Writer.Existing).Value;
        var line = confirmed.Lines[0];
        Assert.Equal((created, false), (line.VariantId!.Value, line.CreatedInCatalog));
        Assert.Equal(version + 1, confirmed.Version);
        // La recibida ya sumó stock con su variante: no se toca.
        Assert.Equal((product.VariantId, receivedVersion), (received.Lines[0].VariantId!.Value, received.Version));
        var corrected = Assert.Single(_fixture.Audit.Entries, entry => entry.Action == PurchasesAuditActions.OrderLineLinked);
        Assert.Equal(["lines"], corrected.ChangedFields);
        Assert.Contains(staysSource.SupplierVariantId, _fixture.Links.Links.Select(link => link.SupplierVariantId!.Value));
    }

    // Dos proveedores con el mismo supplierVariantId (el id es del mayorista de cada uno): cada orden se corrige sólo con el movimiento
    // de su proveedor, y la clave repetida no hace fallar nada.
    [Fact]
    public async Task EachOrderIsMovedOnlyByTheMoveOfItsSupplier()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var existing = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        var first = PendingSource(product, created: true);
        var second = new UnlinkedSource(
            product.VariantId, Guid.CreateVersion7(), first.SupplierVariantId, null, false, _fixture.Now.AddDays(1), "001", "Producto 001", "COP", 100m);
        _fixture.Orders.UnlinkedSources.Add(second);
        var ofFirst = ConfirmedOrderWith(product.VariantId, first.SupplierVariantId, first.SupplierId);
        var ofSecond = ConfirmedOrderWith(product.VariantId, second.SupplierVariantId, second.SupplierId);

        await RunAsync(product.VariantId, [MoveToNew(first, "Guante nitrilo L", "001-2"), MoveTo(second, existing.VariantId)]);

        var created = Assert.Single(_fixture.Writer.Existing).Value;
        Assert.Equal(created, ofFirst.Lines[0].VariantId!.Value);
        Assert.Equal(existing.VariantId, ofSecond.Lines[0].VariantId!.Value);
    }

    [Fact]
    public async Task AnOrderWithAStartedReceptionIsNotTouched()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        PendingSource(product, created: true);
        var moved = PendingSource(product, days: 1);
        var order = ConfirmedOrderWith(product.VariantId, moved.SupplierVariantId, moved.SupplierId);
        _fixture.Started.Started.Add(order.Id.Value);
        var version = order.Version;

        await RunAsync(product.VariantId, [MoveToNew(moved, "Guante nitrilo L", "001-2")]);

        // El WMS ya copió la variante vieja al documento: la orden se queda con ella, y el vínculo sí se separa.
        Assert.Equal((product.VariantId, version), (order.Lines[0].VariantId!.Value, order.Version));
        Assert.DoesNotContain(_fixture.Audit.Entries, entry => entry.Action == PurchasesAuditActions.OrderLineLinked);
        Assert.Contains(_fixture.Links.Links, link => link.SupplierVariantId == moved.SupplierVariantId && link.VariantId != product.VariantId);
    }

    [Fact]
    public async Task ExactlyOneTargetPerMove()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var source = PendingSource(product);
        var both = new ProductReviewMove(source.SupplierId, source.SupplierVariantId, Guid.CreateVersion7(), new NewSupplierProductRequest("A", "B"));
        var neither = new ProductReviewMove(source.SupplierId, source.SupplierVariantId, null, null);

        var asBoth = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, [both]));
        var asNeither = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, [neither]));

        Assert.Equal(["Moves[0].VariantId"], KeysOf(asBoth));
        Assert.Equal(["Moves[0].VariantId"], KeysOf(asNeither));
        Assert.Equal((0, 0), (_fixture.UnitOfWork.Transactions, _fixture.Writer.CreateCalls.Count));
    }

    [Fact]
    public async Task EmptyRepeatedOrSameProductMovesAreFieldErrors()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var other = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        var source = PendingSource(product);
        var move = MoveTo(source, other.VariantId);

        var empty = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, []));
        var nothing = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, null));
        var withNull = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, [null!]));
        var repeated = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, [move, move]));
        var sameProduct = await Assert.ThrowsAsync<ValidationException>(
            () => RunAsync(product.VariantId, [MoveTo(source, product.VariantId)]));
        var withoutIds = await Assert.ThrowsAsync<ValidationException>(
            () => RunAsync(product.VariantId, [new ProductReviewMove(Guid.Empty, Guid.Empty, other.VariantId, null)]));

        Assert.Equal(["Moves"], KeysOf(empty));
        Assert.Equal(["Moves"], KeysOf(nothing));
        Assert.Equal(["Moves[0]"], KeysOf(withNull));
        Assert.Equal(["Moves[1]"], KeysOf(repeated));
        Assert.Equal(["Moves[0].VariantId"], KeysOf(sameProduct));
        Assert.Equal(["Moves[0].SupplierId", "Moves[0].SupplierVariantId"], KeysOf(withoutIds));
    }

    [Fact]
    public async Task AVariantOfAnotherTenantIsAFieldErrorOfItsMove()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var first = PendingSource(product, created: true);
        var second = PendingSource(product, days: 1);

        var failure = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(
            product.VariantId, [MoveToNew(first, "Nuevo", "001-2"), MoveTo(second, Guid.CreateVersion7())]));

        Assert.Equal(["Moves[1].VariantId"], KeysOf(failure));
        // Nada quedó hecho: ni producto creado ni guardado.
        Assert.Equal((0, 0), (_fixture.Writer.CreateCalls.Count, _fixture.UnitOfWork.Saves));
        Assert.Empty(_fixture.Links.Links);
    }

    [Fact]
    public async Task ATakenCodeIs409OnItsMove()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        _fixture.Catalog.Add("001-2", "Ya existe", 0m);
        var first = PendingSource(product, created: true);
        var second = PendingSource(product, days: 1);
        var third = PendingSource(product, days: 2);

        // El primero cae en un código en uso del catálogo; en el segundo caso, dos nuevos con el mismo código libre: el segundo lo recibe.
        var inUse = await Assert.ThrowsAsync<OwnCodeTakenException>(() => RunAsync(
            product.VariantId, [MoveTo(first, _fixture.Catalog.Add("003", "Otro", 0m).VariantId), MoveToNew(second, "A", "001-2")]));
        var twice = await Assert.ThrowsAsync<OwnCodeTakenException>(() => RunAsync(
            product.VariantId, [MoveToNew(second, "A", "001-3"), MoveToNew(third, "B", "001-3")]));

        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, inUse.Code);
        Assert.Equal(["moves[1].newProduct.code"], inUse.FieldErrors.Keys.ToArray());
        Assert.Equal(["moves[1].newProduct.code"], twice.FieldErrors.Keys.ToArray());
        Assert.Equal((0, 0), (_fixture.Writer.CreateCalls.Count, _fixture.UnitOfWork.Saves));
    }

    // CA-1 de la tarjeta 686: pasado el tope, el cuerpo se rechaza sin recorrer la lista. 201 es el literal: un tope que se mueva a otro
    // número tiene que mover también esta prueba. Los 201 son del mismo origen: si alguna regla los recorriera, fallarían en Moves[1]…
    [Fact]
    public async Task TooManyMovesAreRejectedWithoutReadingThem()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var other = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        var source = PendingSource(product);
        var moves = new CountingMoves([.. Enumerable.Repeat(MoveTo(source, other.VariantId), 201)]);

        var failure = await Assert.ThrowsAsync<ValidationException>(() => RunAsync(product.VariantId, moves));

        Assert.Equal(["Moves"], KeysOf(failure));
        Assert.Equal("A split cannot have more than 200 moves.", Assert.Single(failure.Errors).ErrorMessage);
        // NotEmpty puede mirar el primer elemento; ninguna otra regla ni el resolutor lee más.
        Assert.True(moves.Reads <= 1, $"Reads: {moves.Reads}");
        Assert.Equal((0, 0), (_fixture.UnitOfWork.Transactions, _fixture.UnitOfWork.Saves));
    }

    // El borde: 200 pasan la forma y llegan al resolutor, que los rechaza porque ninguno es un origen pendiente.
    [Fact]
    public async Task TheMaximumOfMovesIsAccepted()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var other = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        PendingSource(product);
        var moves = Enumerable.Range(0, 200)
            .Select(_ => new ProductReviewMove(Guid.CreateVersion7(), Guid.CreateVersion7(), other.VariantId, null))
            .ToList();

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(() => RunAsync(product.VariantId, moves));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
    }

    // Una lista que cuenta los elementos que se leen, por el indexador o por el enumerador; el tamaño no cuenta como lectura.
    private sealed class CountingMoves(IReadOnlyList<ProductReviewMove> items) : IReadOnlyList<ProductReviewMove>
    {
        public int Reads { get; private set; }

        public int Count => items.Count;

        public ProductReviewMove this[int index]
        {
            get
            {
                Reads++;
                return items[index];
            }
        }

        public IEnumerator<ProductReviewMove> GetEnumerator()
        {
            foreach (var item in items)
            {
                Reads++;
                yield return item;
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    // Otra persona toma el código entre la consulta y el alta: el catálogo no lo ve al consultar, pero el alta lo rechaza. Es el mismo 409,
    // en el campo de su movimiento, y no se guarda nada (el producto del primer movimiento se deshace con la transacción).
    [Fact]
    public async Task ACodeTakenBetweenTheCheckAndTheCreationIs409OnItsMove()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var first = PendingSource(product, created: true);
        var second = PendingSource(product, days: 1);
        _fixture.Writer.Existing["001-3"] = Guid.CreateVersion7();

        var taken = await Assert.ThrowsAsync<OwnCodeTakenException>(() => RunAsync(
            product.VariantId, [MoveToNew(first, "A", "001-2"), MoveToNew(second, "B", "001-3")]));

        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, taken.Code);
        Assert.Equal(["moves[1].newProduct.code"], taken.FieldErrors.Keys.ToArray());
        Assert.IsAssignableFrom<BuildingBlocks.Domain.DomainException>(taken.InnerException);
        Assert.Equal(0, _fixture.UnitOfWork.Saves);
        Assert.Empty(_fixture.Links.Links);
    }

    [Fact]
    public async Task AMoveOfASourceThatIsNotPendingIs409()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var other = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        var pending = PendingSource(product);
        var stranger = new ProductReviewMove(Guid.CreateVersion7(), Guid.CreateVersion7(), other.VariantId, null);

        var conflict = await Assert.ThrowsAsync<ResourceConflictException>(
            () => RunAsync(product.VariantId, [MoveTo(pending, other.VariantId), stranger]));

        Assert.Equal(PurchasesErrorCodes.ProductReviewResolved, conflict.Code);
        Assert.Equal((0, 0), (_fixture.UnitOfWork.Saves, _fixture.Writer.CreateCalls.Count));
    }

    [Fact]
    public async Task ThePhotoIsCopiedAfterTheCommitAndItsFailureChangesNothing()
    {
        var supplierId = Guid.CreateVersion7();
        _fixture.Suppliers.Add(supplierId, "Mayorista Central", linkedTenantId: PurchaseOrderTestData.SupplierTenantId);
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var source = new UnlinkedSource(product.VariantId, supplierId, Guid.CreateVersion7(), null, false, _fixture.Now, "001", "Guante", "COP", 100m);
        _fixture.Orders.UnlinkedSources.Add(source);
        PendingSource(product, created: true);
        _fixture.Wholesale.Images[source.SupplierVariantId] = new PurchasesLineImage(null, null);
        var copiedAfterCommit = new List<int>();
        var images = new CommitAwareImages(_fixture.UnitOfWork, copiedAfterCommit, fails: true);

        var context = _fixture.Context(null, []);
        await new SplitProductReviewHandler(context, new SplitProductReviewValidator(), _fixture.Resolver(context, images))
            .HandleAsync(new SplitProductReviewCommand(_fixture.TenantId, product.VariantId, [MoveToNew(source, "Guante nitrilo L", "001-2")]), Ct);

        // Se pidió una copia, con el producto creado y el proveedor vinculado, ya con el guardado hecho; su falla no deshizo nada.
        Assert.Equal([1], copiedAfterCommit);
        Assert.Equal(2, _fixture.Links.Links.Count);
        Assert.Equal(
            new PendingProductImage(_fixture.TenantId, PurchaseOrderTestData.SupplierTenantId, source.SupplierVariantId, _fixture.Writer.Existing["001-2"]),
            images.Requested.Single());
    }

    [Fact]
    public async Task SplittingNeedsOrderManageInTheActiveTenant()
    {
        var product = _fixture.Catalog.Add("001", "Guante nitrilo M", 0m);
        var other = _fixture.Catalog.Add("002", "Guante vinilo", 0m);
        var source = PendingSource(product);

        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RunAsync(product.VariantId, [MoveTo(source, other.VariantId)], tenantId: Guid.CreateVersion7()));
        await Assert.ThrowsAsync<RequestForbiddenException>(
            () => RunAsync(product.VariantId, [MoveTo(source, other.VariantId)], permissions: PurchasesPermissions.OrderRead));
        Assert.Equal((0, 0), (_fixture.UnitOfWork.Transactions, _fixture.UnitOfWork.Saves));
        Assert.Empty(_fixture.Orders.UnlinkedSourceRequests);
    }

    // Anota cuántos guardados había cuando se pidió la copia de la foto: tiene que ser después del commit, nunca dentro de él.
    private sealed class CommitAwareImages(FakePurchasesUnitOfWork unitOfWork, List<int> savesAtCopy, bool fails) : IPurchasesProductImages
    {
        public List<PendingProductImage> Requested { get; } = [];

        public Task CopyAsync(PendingProductImage image, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Requested.Add(image);
            savesAtCopy.Add(unitOfWork.Commits);
            return fails ? throw new InvalidOperationException("Storage is down.") : Task.CompletedTask;
        }
    }
}
