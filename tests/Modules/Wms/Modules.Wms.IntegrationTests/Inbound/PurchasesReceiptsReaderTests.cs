using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Purchases.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.IntegrationTests.Incidents;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;
using static Modules.Wms.IntegrationTests.Inbound.ReceivingFixture;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>
/// Tarjeta 615, CA-4: lo que el ledger del WMS dice que entró de cada proveedor, leído por el adaptador real de Bootstrapper
/// (<see cref="IPurchasesReceiptsReader"/>, SQL por nombre sobre <c>wms.stock_movements</c>, <c>wms.receipts</c> y
/// <c>wms.inbound_documents</c>). El ledger guarda la orden de dos formas y las dos cuentan: el inventario básico
/// (<c>PurchaseOrder</c>) y la recepción del WMS (<c>InboundDocument</c>). Si alguien renombra una de esas columnas, esta clase falla.
/// </summary>
public sealed class PurchasesReceiptsReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // La fila de la orden en Compras, la mínima que el adaptador necesita (tenant, proveedor y estado): el WMS de estas pruebas lee
    // las órdenes de un lector en memoria, así que la orden real de Compras se siembra aparte.
    private static async Task InsertOrderAsync(PostgreSqlContainer database, Guid tenantId, Guid orderId, Guid supplierId) =>
        await ExecuteAsync(
            database,
            """
            INSERT INTO purchases.purchase_orders
                (id, tenant_id, number, supplier_id, currency, status, confirmed_with_changes, created_by_member_id, created_at,
                 updated_at, version)
            VALUES (@id, @t, @n, @s, 'COP', 'Confirmed', false, @m, now(), now(), 1)
            """,
            ("id", orderId),
            ("t", tenantId),
            ("n", "OC-" + orderId.ToString("N")[..8]),
            ("s", supplierId),
            ("m", Guid.NewGuid()));

    private static async Task<IReadOnlyDictionary<(Guid SupplierId, Guid VariantId), decimal>?> SumAsync(
        QepApiFactory factory, Guid tenantId, params Guid[] variantIds)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IPurchasesReceiptsReader>()
            .SumReceivedAsync(tenantId, variantIds, Ct);
    }

    [Fact]
    public async Task AWarehouseReceiptCountsForTheSupplierOfItsOrder()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("RR-1");
        var supplier = Guid.CreateVersion7();
        var order = f.ConfirmedOrder(Line(variant, 10));
        await InsertOrderAsync(f.Database, Tenant, order.Id, supplier);
        var document = await f.OpenDocumentAsync(order.Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        await f.CountAsync(receipt.Id, CountBody(variant, 10));
        await f.ConfirmAsync(receipt.Id, receipt.Version);

        var sums = await SumAsync(f.Factory, Tenant, variant);

        Assert.NotNull(sums);
        Assert.Equal(10m, Assert.Single(sums).Value);
        Assert.Equal(10m, sums[(supplier, variant)]);
    }

    [Fact]
    public async Task WhatIsReturnedToTheSupplierIsSubtracted()
    {
        await using var f = await CreateAsync();
        var variant = await f.VariantAsync("RR-2");
        var supplier = Guid.CreateVersion7();
        var order = f.ConfirmedOrder(Line(variant, 10));
        await InsertOrderAsync(f.Database, Tenant, order.Id, supplier);
        var document = await f.OpenDocumentAsync(order.Id);
        var receipt = await f.StartReceiptAsync(document.Id);
        // Llegan 12 de 10: los 2 de más quedan en cuarentena como novedad.
        await f.CountAsync(receipt.Id, CountBody(variant, 12));
        await f.ConfirmAsync(receipt.Id, receipt.Version);
        Assert.Equal(12m, (await SumAsync(f.Factory, Tenant, variant))![(supplier, variant)]);
        var over = (await f.IncidentsOfAsync(document.Id, "OverReceipt")).Single().Id;
        var incident = (await f.Manager.GetFromJsonAsync<IncidentDto>($"{f.Url}/incidents/{over}", Ct))!;

        var response = await f.Manager.PostAsJsonAsync(
            $"{f.Url}/incidents/{over}/resolve",
            new { version = incident.Version, resolution = "ReturnToSupplier", note = "Se devuelve al transportador." },
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Se devuelven 2: entraron 12 y salieron 2.
        Assert.Equal(10m, (await SumAsync(f.Factory, Tenant, variant))![(supplier, variant)]);
    }

    [Fact]
    public async Task ABasicInventoryReceiptCountsToo()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var supplier = Guid.CreateVersion7();
        var order = Guid.CreateVersion7();
        await InsertOrderAsync(database, s.TenantId, order, supplier);

        await PostReceiptAsync(factory, s, order, "PurchaseOrder", 5m);

        Assert.Equal(5m, (await SumAsync(factory, s.TenantId, s.VariantId))![(supplier, s.VariantId)]);
    }

    // Lo que no es una entrada de una orden de compra de ese tenant no cuenta: otro documento, otro motivo, una orden de otro tenant o
    // sin fila en Compras. Y otro tenant no ve nada.
    [Fact]
    public async Task AnAdjustmentOrAnotherTenantDoesNotCount()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var s = await ArrangeAsync(database, factory);
        var supplier = Guid.CreateVersion7();
        var counted = Guid.CreateVersion7();
        var strangers = Guid.CreateVersion7();
        var withoutRow = Guid.CreateVersion7();
        await InsertOrderAsync(database, s.TenantId, counted, supplier);
        // La orden de otro tenant: su fila no es de este tenant aunque el movimiento la nombre.
        await InsertOrderAsync(database, Guid.Parse(OtherTenantId), strangers, Guid.CreateVersion7());

        await PostReceiptAsync(factory, s, counted, "PurchaseOrder", 4m);
        // Entrada de otro tipo de documento con el id de la orden, un ajuste nombrando la orden, la orden ajena y una sin fila.
        await PostReceiptAsync(factory, s, counted, "Adjustment", 100m);
        await PostReceiptAsync(factory, s, counted, "PurchaseOrder", 200m, MovementReason.Adjustment);
        await PostReceiptAsync(factory, s, strangers, "PurchaseOrder", 300m);
        await PostReceiptAsync(factory, s, withoutRow, "PurchaseOrder", 400m);

        var sums = await SumAsync(factory, s.TenantId, s.VariantId);

        Assert.Equal(4m, Assert.Single(sums!).Value);
        Assert.Equal(4m, sums![(supplier, s.VariantId)]);
        // Otro tenant (con el módulo) no ve las entradas de éste.
        await SeedTenantAsync(factory, OtherTenantId);
        Assert.Empty((await SumAsync(factory, Guid.Parse(OtherTenantId), s.VariantId))!);
        // Una variante que no se pidió no viene.
        Assert.Empty((await SumAsync(factory, s.TenantId, Guid.CreateVersion7()))!);
    }

    [Fact]
    public async Task WithTheWmsModuleOffThereIsNoReading()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        // El tenant sólo con Compras: sin el módulo wms el ledger no cuenta como inventario, aunque tenga filas viejas.
        await SeedTenantAsync(factory, OtherTenantId, [Modules.Tenancy.Domain.TenantModuleKeys.Purchases]);

        var sums = await SumAsync(factory, Guid.Parse(OtherTenantId), Guid.CreateVersion7());

        Assert.Null(sums);
    }

    // Una entrada de recibo del proveedor al bin, nombrando el documento que se pida.
    private static async Task PostReceiptAsync(
        QepApiFactory factory,
        LedgerSetup s,
        Guid documentId,
        string documentType,
        decimal quantity,
        MovementReason reason = MovementReason.Receipt) =>
        await PostAsync(
            factory,
            Batch(
                s,
                new LedgerEntry(
                    new StockKey(s.OwnerId, s.Supplier, s.VariantId, null, StockStatus.Available),
                    new StockKey(s.OwnerId, s.BinA, s.VariantId, null, StockStatus.Available),
                    quantity,
                    null,
                    reason,
                    new LedgerDocument(documentType, documentId, null),
                    DateTimeOffset.UtcNow)));
}
