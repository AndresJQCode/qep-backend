using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Outbound;

/// <summary>Quotations visto desde el WMS, en memoria: las pruebas arman pedidos por tenant y cambian su estado o su versión sin pasar por
/// Quotations. Reemplaza al adaptador real de Bootstrapper (<c>OpenAsync(configureServices: …)</c>); el adaptador real lo prueba
/// <c>OrderReaderResolvesTheRealQuotationsSchema</c>.</summary>
internal sealed class FakeOrderReader : IWmsOrderReader
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, (Guid TenantId, WmsSourceOrder Order)> _orders = [];

    public WmsSourceOrder Add(Guid tenantId, WmsSourceOrder order)
    {
        lock (_gate)
        {
            _orders[order.Id] = (tenantId, order);
        }

        return order;
    }

    public void Update(Guid orderId, Func<WmsSourceOrder, WmsSourceOrder> change)
    {
        lock (_gate)
        {
            var current = _orders[orderId];
            _orders[orderId] = current with { Order = change(current.Order) };
        }
    }

    public Task<(IReadOnlyList<WmsReleasableOrder> Items, int Total)> ListReleasableAsync(
        Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var matching = _orders.Values
                .Where(entry => entry.TenantId == tenantId
                    && entry.Order.Status == WmsOrderStatus.Open
                    && entry.Order.Fulfillment == WmsOrderFulfillment.NotPrepared)
                .Where(entry => string.IsNullOrWhiteSpace(search) || entry.Order.Number.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.Order.OrderDate)
                .ToList();
            IReadOnlyList<WmsReleasableOrder> items =
            [
                .. matching.Skip((page - 1) * pageSize).Take(pageSize).Select(entry => new WmsReleasableOrder(
                    entry.Order.Id,
                    entry.Order.Number,
                    entry.Order.Source,
                    entry.Order.CustomerName,
                    entry.Order.CarrierName,
                    entry.Order.OrderDate,
                    entry.Order.Lines.Count(line => line.IsPhysical),
                    entry.Order.Version)),
            ];
            return Task.FromResult((items, matching.Count));
        }
    }

    public Task<WmsSourceOrder?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(
                _orders.TryGetValue(orderId, out var entry) && entry.TenantId == tenantId ? entry.Order : null);
        }
    }
}

/// <summary>Una base, la API, el tenant, una bodega con un bin de picking y una variante, y quien llama con todos los permisos: lo que casi toda
/// prueba de pedidos de salida necesita. El inventario básico se simula escribiendo la fila <c>Reserved</c> y las reservas de demanda por los
/// mismos puertos que usa el consumidor.</summary>
internal sealed class OutboundFixture : IAsyncDisposable
{
    private readonly PostgreSqlContainer _database;

    private OutboundFixture(PostgreSqlContainer database, QepApiFactory factory, FakeOrderReader orders, LedgerSetup setup)
    {
        _database = database;
        Factory = factory;
        Orders = orders;
        Setup = setup;
    }

    public static Guid Tenant { get; } = Guid.Parse(TenantId);

    public PostgreSqlContainer Database => _database;

    public QepApiFactory Factory { get; }

    public FakeOrderReader Orders { get; }

    public LedgerSetup Setup { get; }

    public HttpClient Manager => Setup.Manager;

    public Guid WarehouseId => Setup.WarehouseId;

    /// <summary>El bin de picking (<c>A-01-02</c>) y la variante <c>V1</c> que trae <see cref="WmsLedgerSeeding.ArrangeAsync"/>.</summary>
    public Guid Bin => Setup.BinA;

    public Guid Variant => Setup.VariantId;

    public string Url { get; } = WmsUrl();

    public static async Task<OutboundFixture> CreateAsync()
    {
        var orders = new FakeOrderReader();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.RemoveAll<IWmsOrderReader>();
            services.AddSingleton<IWmsOrderReader>(orders);
        });
        var setup = await ArrangeAsync(database, factory);
        return new OutboundFixture(database, factory, orders, setup);
    }

    public (Guid LineId, Guid VariantId, decimal Quantity, bool Physical) Line(decimal quantity, Guid? variant = null, bool physical = true) =>
        (Guid.CreateVersion7(), variant ?? Variant, quantity, physical);

    /// <summary>Un pedido abierto y sin preparar con esas líneas, ya <c>Reserved</c> en el inventario básico (con su reserva de demanda por línea
    /// física, salvo las de <paramref name="skipDemandFor"/>, que el inventario básico habría apartado por lote o serie).</summary>
    public async Task<WmsSourceOrder> ReservedOrderAsync(
        IReadOnlyList<(Guid LineId, Guid VariantId, decimal Quantity, bool Physical)> lines,
        string source = "Shopify",
        long version = 1,
        IReadOnlySet<Guid>? skipDemandFor = null)
    {
        var order = Orders.Add(
            Tenant,
            new WmsSourceOrder(
                Guid.CreateVersion7(),
                $"PED-{Random.Shared.Next(1000, 9999)}",
                source,
                WmsOrderStatus.Open,
                WmsOrderFulfillment.NotPrepared,
                version,
                "Cliente SA",
                "Transportadora",
                new DateOnly(2026, 11, 28),
                [.. lines.Select(line => new WmsOrderLine(line.LineId, line.VariantId, line.Quantity, line.Physical))]));
        await SeedStateAsync(order.Id, DocumentStockStatus.Reserved, version);
        await SeedDemandAsync(order, skipDemandFor ?? new HashSet<Guid>());
        return order;
    }

    public async Task SeedStateAsync(Guid orderId, DocumentStockStatus status, long version)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var state = DocumentStockState.Create(Tenant, InventoryDocumentTypes.Order, orderId, DateTimeOffset.UtcNow);
        state.Advance(version, status, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IDocumentStockStates>().Add(state);
        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Lo que hace el procesador del inventario básico por mensaje, sin el reclamo del outbox: una transacción, el aplicador y el guardado.
    /// El payload lleva el tenant, el id del pedido, la versión y la hora, más lo que pida <paramref name="extra"/>.</summary>
    public async Task ApplyEventAsync(string eventName, Guid orderId, long version, Dictionary<string, object?>? extra = null)
    {
        var at = DateTimeOffset.UtcNow;
        var payload = new Dictionary<string, object?>
        {
            ["tenantId"] = Tenant,
            ["orderId"] = orderId,
            ["version"] = version,
            ["occurredAt"] = at,
        };
        foreach (var (key, value) in extra ?? [])
        {
            payload[key] = value;
        }

        await using var scope = Factory.Services.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>();
        await using var transaction = await unitOfWork.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await scope.ServiceProvider.GetRequiredService<IInventoryEventApplier>().ApplyAsync(
            new InventoryMessage(Guid.CreateVersion7(), eventName, System.Text.Json.JsonSerializer.Serialize(payload), at, 1),
            TestContext.Current.CancellationToken);
        await unitOfWork.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Las líneas de un evento <c>created</c> o <c>edited</c> de Quotations (camelCase, como las publica el outbox).</summary>
    public static object[] EventLines(WmsSourceOrder order) =>
        [.. order.Lines.Select(line => new
        {
            lineId = line.LineId,
            variantId = line.VariantId,
            quantity = line.Quantity,
            productKind = line.IsPhysical ? "Physical" : "Service",
        })];

    private async Task SeedDemandAsync(WmsSourceOrder order, IReadOnlySet<Guid> skip)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var demand = scope.ServiceProvider.GetRequiredService<IDemandReservations>();
        foreach (var line in order.Lines.Where(line => line.IsPhysical && !skip.Contains(line.LineId)))
        {
            await demand.OpenAsync(
                new DemandLine(Tenant, Setup.OwnerId, line.VariantId, line.Quantity, InventoryDocumentTypes.Order, order.Id, line.LineId),
                WarehouseId,
                TestContext.Current.CancellationToken);
        }

        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    public Task StockAsync(Guid location, decimal quantity, Guid? variant = null, Guid? lot = null) =>
        WmsLedgerSeeding.StockAsync(Factory, Setup, location, quantity, lot, variant);

    // --- HTTP ---

    public Task<HttpResponseMessage> ReleaseRawAsync(Guid orderId, Guid? warehouseId = null, string? key = null, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Url}/outbound-orders")
        {
            Content = JsonContent.Create(new { orderId, warehouseId = warehouseId ?? WarehouseId, dueAt = (DateTimeOffset?)null }),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return (client ?? Manager).SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<OutboundOrderDto> ReleaseAsync(Guid orderId)
    {
        var response = await ReleaseRawAsync(orderId);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(TestContext.Current.CancellationToken))!;
    }

    public Task<HttpResponseMessage> AllocateRawAsync(Guid id, long version, HttpClient? client = null) =>
        (client ?? Manager).PostAsJsonAsync($"{Url}/outbound-orders/{id}/allocate", new { version }, TestContext.Current.CancellationToken);

    public async Task<OutboundOrderDto> AllocateAsync(Guid id, long version)
    {
        var response = await AllocateRawAsync(id, version);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(TestContext.Current.CancellationToken))!;
    }

    public Task<HttpResponseMessage> CancelRawAsync(Guid id, long version, string? reason = "Cliente desistió", HttpClient? client = null) =>
        (client ?? Manager).PostAsJsonAsync($"{Url}/outbound-orders/{id}/cancel", new { reason, version }, TestContext.Current.CancellationToken);

    public async Task<OutboundOrderDto> GetAsync(Guid id, HttpClient? client = null)
    {
        var response = await (client ?? Manager).GetAsync($"{Url}/outbound-orders/{id}", TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<OutboundOrderDto>(TestContext.Current.CancellationToken))!;
    }

    // --- Lo que quedó en la base ---

    public Task<string> StateOfAsync(Guid orderId) =>
        ScalarAsync<string>(
            _database,
            "SELECT status FROM wms.document_stock_states WHERE tenant_id = @t AND document_type = 'Order' AND document_id = @id",
            ("t", Tenant),
            ("id", orderId));

    /// <summary>Las reservas del pedido por nivel: <c>demanda</c> (sin ubicación) y <c>asignación</c>, con estado y cantidad, en orden de creación.</summary>
    public Task<string> ReservationsAsync(Guid orderId, bool located) =>
        ScalarAsync<string>(
            _database,
            """
            SELECT coalesce(string_agg(status || ':' || trim_scale(quantity)::text, ',' ORDER BY created_at, id), '')
            FROM wms.reservations
            WHERE tenant_id = @t AND demand_id = @d AND ((location_id IS NOT NULL) = @located)
            """,
            ("t", Tenant),
            ("d", orderId),
            ("located", located));

    public Task<decimal> ReservedAtAsync(Guid location, Guid? variant = null, Guid? lot = null) =>
        ScalarAsync<decimal>(
            _database,
            """
            SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances
            WHERE location_id = @location AND variant_id = @variant AND status = 'Available' AND lot_id IS NOT DISTINCT FROM @lot::uuid
            """,
            ("location", location),
            ("variant", variant ?? Variant),
            ("lot", lot));

    public Task<decimal> TotalReservedAsync(Guid? variant = null) =>
        ScalarAsync<decimal>(
            _database,
            "SELECT coalesce(sum(reserved), 0) FROM wms.stock_balances WHERE tenant_id = @t AND variant_id = @variant",
            ("t", Tenant),
            ("variant", variant ?? Variant));

    public async ValueTask DisposeAsync()
    {
        Manager.Dispose();
        Factory.Dispose();
        await _database.DisposeAsync();
    }
}
