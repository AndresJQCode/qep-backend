using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Purchases.Domain;
using static Modules.Purchases.IntegrationTests.PurchasesApiHarness;

namespace Modules.Purchases.IntegrationTests;

/// <summary>
/// Tarjeta 611: la tabla <c>purchases.supplier_products</c> por el repositorio y el unit of work reales. Los dos choques de
/// unicidad se traducen por nombre de índice, y los bloqueos de <c>FOR UPDATE</c> se toman en el orden del id.
/// </summary>
public sealed class SupplierProductPersistenceTests(SharedPurchasesHost host) : IClassFixture<SharedPurchasesHost>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private QepApiFactory Factory => host.Factory;

    [Fact]
    public async Task ALinkedAndAPendingRowRoundTrip()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariantA = Guid.NewGuid();
        var supplierVariantB = Guid.NewGuid();
        await AddAsync(
            SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariantA, "001", scenario.VariantA, Now));
        await AddAsync(
            SupplierProduct.ForNewProduct(
                scenario.TenantId, scenario.SupplierId, supplierVariantB, "002", " Guante nuevo ", " 002-2 ", Now));

        await using var scope = Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();

        var found = await repository.FindManyAsync(
            scenario.TenantId, scenario.SupplierId, [supplierVariantA, supplierVariantB], Ct);
        Assert.Equal(2, found.Count);
        var linked = found.Single(link => link.SupplierVariantId == supplierVariantA);
        Assert.Equal(scenario.VariantA, linked.VariantId);
        var pending = found.Single(link => link.SupplierVariantId == supplierVariantB);
        Assert.True(pending.IsPending);
        Assert.Equal("Guante nuevo", pending.NewProductName);
        Assert.Equal("002-2", pending.NewProductCode);

        var byVariant = await repository.ListByVariantsAsync(scenario.TenantId, [scenario.VariantA, scenario.VariantB], Ct);
        Assert.Equal(supplierVariantA, Assert.Single(byVariant).SupplierVariantId);

        var codes = await repository.FindPendingCodesAsync(scenario.TenantId, ["001", "002-2", "003"], Ct);
        Assert.Equal(["002-2"], codes.ToList());

        // Otro tenant no ve nada.
        using var other = await NewScenarioAsync(Factory);
        Assert.Empty(await repository.FindManyAsync(other.TenantId, scenario.SupplierId, [supplierVariantA], Ct));
        Assert.Empty(await repository.FindPendingCodesAsync(other.TenantId, ["002-2"], Ct));
    }

    [Fact]
    public async Task TheSameSupplierVariantTwiceIsALinkConflictButAnotherSupplierIsNot()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Otro proveedor");
        var supplierVariant = Guid.NewGuid();
        await AddAsync(SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariant, "001", scenario.VariantA, Now));

        var conflict = await Assert.ThrowsAsync<SupplierProductLinkConflictException>(() =>
            AddAsync(SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariant, "001", scenario.VariantB, Now)));

        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, conflict.Code);
        await AddAsync(SupplierProduct.LinkedTo(scenario.TenantId, otherSupplier, supplierVariant, "001", scenario.VariantB, Now));
    }

    [Fact]
    public async Task TwoPendingLinksWithTheSameOwnCodeAreAnOwnCodeConflict()
    {
        using var scenario = await NewScenarioAsync(Factory);
        await AddAsync(
            SupplierProduct.ForNewProduct(scenario.TenantId, scenario.SupplierId, Guid.NewGuid(), "001", "Guante", "001-2", Now));

        var conflict = await Assert.ThrowsAsync<OwnCodeTakenException>(() =>
            AddAsync(
                SupplierProduct.ForNewProduct(scenario.TenantId, scenario.SupplierId, Guid.NewGuid(), "002", "Otro", "001-2", Now)));

        Assert.Equal(PurchasesErrorCodes.OwnCodeTaken, conflict.Code);
        Assert.Equal(["newProduct.code"], conflict.FieldErrors.Keys.ToList());
    }

    [Fact]
    public async Task TheRowsForUpdateComeTrackedInIdOrderAndSaveTheirChanges()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariants = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        foreach (var supplierVariant in supplierVariants)
        {
            await AddAsync(
                SupplierProduct.ForNewProduct(
                    scenario.TenantId, scenario.SupplierId, supplierVariant, "001", "Guante", $"C-{supplierVariant:N}", Now));
        }

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();
            await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>()
                .BeginTransactionAsync(Ct);
            var rows = await repository.FindManyForUpdateAsync(scenario.TenantId, scenario.SupplierId, supplierVariants, Ct);

            Assert.Equal(4, rows.Count);
            Assert.Equal(rows.Select(row => row.Id.Value).Order().ToList(), rows.Select(row => row.Id.Value).ToList());
            rows[0].LinkTo(scenario.VariantA, Now.AddMinutes(1));
            await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var verify = Factory.Services.CreateAsyncScope();
        var saved = await verify.ServiceProvider.GetRequiredService<ISupplierProductRepository>()
            .ListByVariantsAsync(scenario.TenantId, [scenario.VariantA], Ct);
        var link = Assert.Single(saved);
        Assert.False(link.IsPending);
        Assert.Null(link.NewProductCode);
    }

    // Tarjeta 615, CA-2: dos vínculos preferidos de la misma variante propia. El candado de la variante lo evita en el flujo normal;
    // acá se guarda a la fuerza y el índice único parcial es la última red: 412, nunca un 500.
    [Fact]
    public async Task TwoPreferredLinksOfAVariantAreAConcurrencyConflict()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Otro proveedor");
        var first = SupplierProduct.ForExternal(scenario.TenantId, scenario.SupplierId, scenario.VariantA, "A-1", SupplierCost.From(100m, "COP"), Now);
        first.SetPreferred(true, Now);
        await AddAsync(first);
        var second = SupplierProduct.ForExternal(scenario.TenantId, otherSupplier, scenario.VariantA, "B-1", SupplierCost.From(100m, "COP"), Now);
        second.SetPreferred(true, Now);

        var conflict = await Assert.ThrowsAsync<RequestConcurrencyException>(() => AddAsync(second));

        Assert.Equal("concurrency.conflict", conflict.Code);
        // Uno sin marcar sí entra, y otra variante tiene su propio preferido.
        await AddAsync(SupplierProduct.ForExternal(scenario.TenantId, otherSupplier, scenario.VariantA, "B-1", SupplierCost.From(100m, "COP"), Now));
        var onOtherVariant = SupplierProduct.ForExternal(scenario.TenantId, scenario.SupplierId, scenario.VariantB, null, SupplierCost.From(100m, "COP"), Now);
        onOtherVariant.SetPreferred(true, Now);
        await AddAsync(onOtherVariant);
    }

    [Fact]
    public async Task TheSameExternalSupplierAndVariantTwiceIsALinkConflict()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Otro proveedor");
        await AddAsync(SupplierProduct.ForExternal(scenario.TenantId, scenario.SupplierId, scenario.VariantA, "A-1", SupplierCost.From(100m, "COP"), Now));

        var conflict = await Assert.ThrowsAsync<SupplierProductLinkConflictException>(() =>
            AddAsync(SupplierProduct.ForExternal(scenario.TenantId, scenario.SupplierId, scenario.VariantA, "A-2", SupplierCost.From(200m, "COP"), Now)));

        Assert.Equal(PurchasesErrorCodes.SupplierProductAlreadyLinked, conflict.Code);
        // Otro proveedor con la misma variante, y el mismo proveedor con otra variante, sí entran.
        await AddAsync(SupplierProduct.ForExternal(scenario.TenantId, otherSupplier, scenario.VariantA, "A-1", SupplierCost.From(100m, "COP"), Now));
        await AddAsync(SupplierProduct.ForExternal(scenario.TenantId, scenario.SupplierId, scenario.VariantB, "A-1", SupplierCost.From(100m, "COP"), Now));
    }

    // Tarjeta 680, CA-4: el costo es un valor opcional de dos columnas; sin costo ambas quedan nulas y se lee `null`, no un costo a medias.
    [Fact]
    public async Task ALinkWithoutCostRoundTripsAsNullAndLaterTakesOne()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var link = SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, Guid.NewGuid(), "001", scenario.VariantA, Now);
        await AddAsync(link);

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();
            Assert.Null((await repository.FindAsync(scenario.TenantId, link.Id, Ct))!.Cost);
        }

        await using (var scope = Factory.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>();
            await using var transaction = await unitOfWork.BeginTransactionAsync(Ct);
            var tracked = (await repository.FindForUpdateAsync(scenario.TenantId, link.Id, Ct))!;
            Assert.True(tracked.RecordCost(SupplierCost.From(9000m, "COP"), Now.AddMinutes(1)));
            await unitOfWork.SaveChangesAsync(Ct);
            await transaction.CommitAsync(Ct);
        }

        await using var verify = Factory.Services.CreateAsyncScope();
        var found = (await verify.ServiceProvider.GetRequiredService<ISupplierProductRepository>().FindAsync(scenario.TenantId, link.Id, Ct))!;
        Assert.Equal((9000m, "COP", 2L), (found.Cost!.UnitCost, found.Cost.Currency, found.Version));
    }

    // Tarjeta 680, CA-4: las cuatro lecturas con FOR UPDATE son SQL crudo y leen las columnas del mapeo por defecto de EF; el costo
    // (tipo complejo) se llama ahí Cost_UnitCost y Cost_Currency. Sin el alias, la lectura falla con «required column not present».
    [Theory]
    [InlineData(nameof(ISupplierProductRepository.FindManyForUpdateAsync))]
    [InlineData(nameof(ISupplierProductRepository.FindForUpdateAsync))]
    [InlineData(nameof(ISupplierProductRepository.ListByVariantForUpdateAsync))]
    [InlineData(nameof(ISupplierProductRepository.FindBySupplierVariantsForUpdateAsync))]
    public async Task EveryReadForUpdateBringsTheCost(string method)
    {
        using var scenario = await NewScenarioAsync(Factory);
        var supplierVariant = Guid.NewGuid();
        var link = SupplierProduct.LinkedTo(scenario.TenantId, scenario.SupplierId, supplierVariant, "001", scenario.VariantA, Now);
        Assert.True(link.RecordCost(SupplierCost.From(9000m, "COP"), Now.AddMinutes(1)));
        await AddAsync(link);

        await using var scope = Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();
        await using var transaction = await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().BeginTransactionAsync(Ct);

        IReadOnlyList<SupplierProduct> rows = method switch
        {
            nameof(ISupplierProductRepository.FindManyForUpdateAsync) =>
                await repository.FindManyForUpdateAsync(scenario.TenantId, scenario.SupplierId, [supplierVariant], Ct),
            nameof(ISupplierProductRepository.FindForUpdateAsync) =>
                [(await repository.FindForUpdateAsync(scenario.TenantId, link.Id, Ct))!],
            nameof(ISupplierProductRepository.ListByVariantForUpdateAsync) =>
                await repository.ListByVariantForUpdateAsync(scenario.TenantId, scenario.VariantA, Ct),
            nameof(ISupplierProductRepository.FindBySupplierVariantsForUpdateAsync) =>
                await repository.FindBySupplierVariantsForUpdateAsync(scenario.TenantId, scenario.SupplierId, [scenario.VariantA], Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(method), method, null),
        };

        var found = Assert.Single(rows);
        Assert.Equal((link.Id, 9000m, "COP"), (found.Id, found.Cost!.UnitCost, found.Cost.Currency));
    }

    [Fact]
    public async Task AnExternalLinkRoundTripsItsCostAndCode()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var link = SupplierProduct.ForExternal(scenario.TenantId, scenario.SupplierId, scenario.VariantA, null, SupplierCost.From(12500.5m, "COP"), Now);
        link.SetPreferred(true, Now.AddMinutes(1));
        await AddAsync(link);

        await using var scope = Factory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>();
        var found = Assert.Single(await repository.ListByVariantsAsync(scenario.TenantId, [scenario.VariantA], Ct));

        Assert.Null(found.SupplierVariantId);
        Assert.Null(found.SupplierCode);
        Assert.Equal((12500.5m, "COP", true, 2L), (found.Cost?.UnitCost, found.Cost?.Currency, found.IsPreferred, found.Version));
        Assert.Equal(link.Id, (await repository.FindAsync(scenario.TenantId, link.Id, Ct))!.Id);
        // Otro tenant no lo ve por id.
        Assert.Null(await repository.FindAsync(Guid.NewGuid(), link.Id, Ct));
    }

    // Tarjeta 615, CA-4: lo comprado por proveedor y variante. Suma sólo lo confirmado de las órdenes Received, la fecha es la de
    // confirmación de la orden más reciente que lo trajo, y no entran una línea rechazada, una orden cancelada ni otro tenant.
    [Fact]
    public async Task PurchasesAreSummarizedBySupplierAndVariant()
    {
        using var scenario = await NewScenarioAsync(Factory);
        var otherSupplier = await CreateSupplierAsync(scenario.Manager, scenario.TenantId, "Otro proveedor");

        // Recibida: 8 de la variante A (pidió 10) y la B rechazada.
        var received = await ConfirmedOrderAsync(
            scenario, scenario.SupplierId, (scenario.VariantA, 10m, 100m, 8m), (scenario.VariantB, 5m, 100m, 0m));
        received = await TransitionAsync(scenario.Manager, scenario.TenantId, received, "receive");
        // Confirmada sin recibir: cuenta para la fecha, no para la cantidad.
        var confirmed = await ConfirmedOrderAsync(scenario, scenario.SupplierId, (scenario.VariantA, 4m, 100m, 4m));
        // Cancelada: no cuenta.
        var cancelled = await CreateOrderAsync(
            scenario.Manager, scenario.TenantId, OrderBody(scenario.SupplierId, (scenario.VariantA, 6m, 100m)));
        var sent = await TransitionAsync(scenario.Manager, scenario.TenantId, cancelled, "send");
        await TransitionAsync(scenario.Manager, scenario.TenantId, sent, "cancel");
        // Otro proveedor: sólo confirmada.
        var other = await ConfirmedOrderAsync(scenario, otherSupplier, (scenario.VariantA, 3m, 100m, 3m));

        // Otro tenant con su propia compra: no mezcla.
        using var stranger = await NewScenarioAsync(Factory);
        var strangerOrder = await ConfirmedOrderAsync(stranger, stranger.SupplierId, (stranger.VariantA, 7m, 100m, 7m));
        await TransitionAsync(stranger.Manager, stranger.TenantId, strangerOrder, "receive");

        await using var scope = Factory.Services.CreateAsyncScope();
        var orders = scope.ServiceProvider.GetRequiredService<IPurchaseOrderRepository>();
        var summary = await orders.SummarizePurchasesAsync(scenario.TenantId, [scenario.VariantA, scenario.VariantB, scenario.VariantC], Ct);

        Assert.Equal(2, summary.Count);
        var main = summary.Single(row => row.SupplierId == scenario.SupplierId);
        Assert.Equal((scenario.VariantA, 8m), (main.VariantId, main.ConfirmedReceivedQuantity));
        Assert.Equal(ConfirmedAt(confirmed), main.LastPurchasedAt);
        Assert.NotEqual(ConfirmedAt(received), main.LastPurchasedAt);
        var secondary = summary.Single(row => row.SupplierId == otherSupplier);
        Assert.Equal((scenario.VariantA, 0m, ConfirmedAt(other)), (secondary.VariantId, secondary.ConfirmedReceivedQuantity, secondary.LastPurchasedAt));

        // Sin variantes pedidas no hay consulta, y las de otro tenant no entran.
        Assert.Empty(await orders.SummarizePurchasesAsync(scenario.TenantId, [], Ct));
        Assert.Empty(await orders.SummarizePurchasesAsync(scenario.TenantId, [stranger.VariantA], Ct));
        Assert.Empty(await orders.SummarizePurchasesAsync(stranger.TenantId, [scenario.VariantA], Ct));
        var strangerSummary = Assert.Single(await orders.SummarizePurchasesAsync(stranger.TenantId, [stranger.VariantA], Ct));
        Assert.Equal(7m, strangerSummary.ConfirmedReceivedQuantity);
    }

    private static DateTimeOffset? ConfirmedAt(PurchaseOrderDetailDto order) =>
        order.History.Where(entry => entry.Status == "Confirmed").Max(entry => (DateTimeOffset?)entry.At);

    // Crea, envía y confirma una orden externa; cada línea trae lo confirmado (0 la rechaza).
    private static async Task<PurchaseOrderDetailDto> ConfirmedOrderAsync(
        PurchasesScenario scenario,
        Guid supplierId,
        params (Guid VariantId, decimal Quantity, decimal UnitCost, decimal ConfirmedQuantity)[] lines)
    {
        var draft = await CreateOrderAsync(
            scenario.Manager,
            scenario.TenantId,
            OrderBody(supplierId, [.. lines.Select(line => (line.VariantId, line.Quantity, line.UnitCost))]));
        var sent = await TransitionAsync(scenario.Manager, scenario.TenantId, draft, "send");
        var response = await WriteAsync(
            scenario.Manager,
            HttpMethod.Post,
            $"{OrderUrl(scenario.TenantId, sent.Id)}/confirm",
            sent.Version,
            ConfirmBody([.. sent.Lines.Select(line => (
                line.Id,
                lines.Single(input => input.VariantId == line.VariantId).ConfirmedQuantity,
                line.UnitCost!.Value))]));
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<PurchaseOrderDetailDto>(Ct))!;
    }

    private async Task AddAsync(SupplierProduct link)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ISupplierProductRepository>().Add(link);
        await scope.ServiceProvider.GetRequiredService<IPurchasesUnitOfWork>().SaveChangesAsync(Ct);
    }
}
