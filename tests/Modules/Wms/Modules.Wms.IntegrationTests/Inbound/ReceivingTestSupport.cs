using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Testcontainers.PostgreSql;
using static Modules.Wms.IntegrationTests.WmsApiHarness;

namespace Modules.Wms.IntegrationTests.Inbound;

/// <summary>Compras visto desde el WMS, en memoria: las pruebas arman órdenes por tenant y cambian su estado sin pasar por Compras.
/// Reemplaza al adaptador real de Bootstrapper (<c>OpenAsync(configureServices: …)</c>).</summary>
internal sealed class FakePurchaseOrderReader : IWmsPurchaseOrderReader
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, (Guid TenantId, WmsPurchaseOrder Order, DateTimeOffset ConfirmedAt)> _orders = [];

    public WmsPurchaseOrder Add(Guid tenantId, WmsPurchaseOrder order, DateTimeOffset? confirmedAt = null)
    {
        lock (_gate)
        {
            _orders[order.Id] = (tenantId, order, confirmedAt ?? DateTimeOffset.UtcNow);
        }

        return order;
    }

    public void SetStatus(Guid orderId, WmsPurchaseOrderStatus status)
    {
        lock (_gate)
        {
            var current = _orders[orderId];
            _orders[orderId] = current with { Order = current.Order with { Status = status } };
        }
    }

    /// <summary>Una línea de una orden vinculada gana variante después de confirmarse (spec T3a §12 I2).</summary>
    public void SetLineVariant(Guid orderId, Guid lineId, Guid variantId)
    {
        lock (_gate)
        {
            var current = _orders[orderId];
            var lines = current.Order.Lines.Select(line => line.LineId == lineId ? line with { VariantId = variantId } : line).ToList();
            _orders[orderId] = current with { Order = current.Order with { Lines = lines } };
        }
    }

    public Task<(IReadOnlyList<WmsReceivableOrder> Items, int Total)> ListReceivableAsync(
        Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var matching = _orders.Values
                .Where(entry => entry.TenantId == tenantId && entry.Order.Status == WmsPurchaseOrderStatus.Confirmed)
                .Where(entry => string.IsNullOrWhiteSpace(search)
                    || entry.Order.Number.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || entry.Order.SupplierName.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(entry => entry.ConfirmedAt)
                .ToList();
            IReadOnlyList<WmsReceivableOrder> items =
            [
                .. matching.Skip((page - 1) * pageSize).Take(pageSize).Select(entry => new WmsReceivableOrder(
                    entry.Order.Id, entry.Order.Number, entry.Order.SupplierName, entry.ConfirmedAt, entry.Order.Lines.Count)),
            ];
            return Task.FromResult((items, matching.Count));
        }
    }

    public Task<WmsPurchaseOrder?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(
                _orders.TryGetValue(id, out var entry) && entry.TenantId == tenantId ? entry.Order : null);
        }
    }
}

/// <summary>Una base, la API, el tenant con la recepción encendida, una bodega y quien llama con membresía: lo que casi toda prueba
/// de recepción necesita. Las pruebas encienden el ajuste escribiendo la fila (T3a no tiene ruta que lo encienda).</summary>
internal sealed class ReceivingFixture : IAsyncDisposable
{
    private readonly PostgreSqlContainer _database;

    private ReceivingFixture(
        PostgreSqlContainer database, QepApiFactory factory, FakePurchaseOrderReader orders, HttpClient manager, Guid memberId, Guid warehouseId)
    {
        _database = database;
        Factory = factory;
        Orders = orders;
        Manager = manager;
        MemberId = memberId;
        WarehouseId = warehouseId;
    }

    public static Guid Tenant { get; } = Guid.Parse(TenantId);

    public PostgreSqlContainer Database => _database;

    public QepApiFactory Factory { get; }

    public FakePurchaseOrderReader Orders { get; }

    /// <summary>Quien llama: todos los permisos del módulo, con membresía activa.</summary>
    public HttpClient Manager { get; }

    public Guid MemberId { get; }

    public Guid WarehouseId { get; }

    public string Url { get; } = WmsUrl();

    public static async Task<ReceivingFixture> CreateAsync(bool receivingEnabled = true)
    {
        var orders = new FakePurchaseOrderReader();
        var (database, factory) = await OpenAsync(configureServices: services =>
        {
            services.RemoveAll<IWmsPurchaseOrderReader>();
            services.AddSingleton<IWmsPurchaseOrderReader>(orders);
        });
        var manager = CreateManager(factory);
        var memberId = await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var fixture = new ReceivingFixture(database, factory, orders, manager, memberId, warehouse.Id);
        if (receivingEnabled)
        {
            await fixture.SetReceivingAsync(true);
        }

        return fixture;
    }

    public async Task SetReceivingAsync(bool enabled) =>
        await ExecuteAsync(
            _database,
            """
            INSERT INTO wms.settings (tenant_id, receiving_enabled, version, updated_at) VALUES (@t, @e, 1, now())
            ON CONFLICT (tenant_id) DO UPDATE SET receiving_enabled = @e
            """,
            ("t", Tenant),
            ("e", enabled));

    public Task<Guid> VariantAsync(string code, string? barcode = null, string name = "Producto") =>
        CreateVariantAsync(Factory, code, barcode, [1], name);

    /// <summary>Una orden <c>Confirmed</c> con esas líneas (id de línea, variante o nula, cantidad confirmada).</summary>
    public WmsPurchaseOrder ConfirmedOrder(params (Guid LineId, Guid? VariantId, decimal Qty)[] lines) =>
        Orders.Add(
            Tenant,
            new WmsPurchaseOrder(
                Guid.CreateVersion7(),
                $"OC-{Random.Shared.Next(1000, 9999)}",
                WmsPurchaseOrderStatus.Confirmed,
                "Proveedor SA",
                [.. lines.Select((line, index) => new WmsPurchaseOrderLine(line.LineId, line.VariantId, $"COD-{index + 1}", $"Producto {index + 1}", line.Qty))]));

    public static (Guid LineId, Guid? VariantId, decimal Qty) Line(Guid? variantId, decimal qty) => (Guid.CreateVersion7(), variantId, qty);

    // --- HTTP ---

    public async Task<HttpResponseMessage> OpenRawAsync(Guid orderId, Guid? warehouseId = null, string? key = null, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Url}/inbound-documents")
        {
            Content = JsonContent.Create(new { sourceType = "PurchaseOrder", sourceId = orderId, warehouseId = warehouseId ?? WarehouseId }),
        };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return await (client ?? Manager).SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<InboundDocumentDto> OpenDocumentAsync(Guid orderId, Guid? warehouseId = null)
    {
        var response = await OpenRawAsync(orderId, warehouseId);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<InboundDocumentDto>(TestContext.Current.CancellationToken))!;
    }

    public async Task<InboundDocumentDto> GetDocumentAsync(Guid documentId)
    {
        var response = await Manager.GetAsync($"{Url}/inbound-documents/{documentId}", TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<InboundDocumentDto>(TestContext.Current.CancellationToken))!;
    }

    public Task<HttpResponseMessage> StartReceiptRawAsync(Guid documentId, string? key = null, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Url}/inbound-documents/{documentId}/receipts");
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return (client ?? Manager).SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<ReceiptDto> StartReceiptAsync(Guid documentId, HttpClient? client = null)
    {
        var response = await StartReceiptRawAsync(documentId, client: client);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<ReceiptDto>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>El cuerpo de un conteo: lo que manda el celular al escanear.</summary>
    public static object CountBody(
        Guid variantId,
        decimal delta,
        Guid? lineId = null,
        string? lot = null,
        DateOnly? expiresOn = null,
        string condition = "Good",
        Guid[]? photos = null,
        bool unreadable = false,
        bool lotUnknown = false) =>
        new
        {
            variantId,
            sourceLineId = lineId,
            delta,
            lotCode = lot,
            expiresOn,
            condition,
            photoFileIds = photos ?? [],
            rawCode = (string?)null,
            deviceId = "zebra-01",
            countedAt = DateTimeOffset.UtcNow,
            unreadableLabel = unreadable,
            lotUnknown,
        };

    public Task<HttpResponseMessage> CountRawAsync(Guid receiptId, object body, string? key = null, HttpClient? client = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Url}/receipts/{receiptId}/counts") { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return (client ?? Manager).SendAsync(request, TestContext.Current.CancellationToken);
    }

    public async Task<ReceiptCountResultDto> CountAsync(Guid receiptId, object body, HttpClient? client = null)
    {
        var response = await CountRawAsync(receiptId, body, client: client);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<ReceiptCountResultDto>(TestContext.Current.CancellationToken))!;
    }

    public async Task<ReceiptDto> GetReceiptAsync(Guid receiptId, HttpClient? client = null)
    {
        var response = await (client ?? Manager).GetAsync($"{Url}/receipts/{receiptId}", TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, await BodyAsync(response));
        return (await response.Content.ReadFromJsonAsync<ReceiptDto>(TestContext.Current.CancellationToken))!;
    }

    /// <summary>Otro operario del mismo tenant: su membresía y un cliente con todos los permisos (separación de funciones, dos celulares).</summary>
    public async Task<(HttpClient Client, Guid MemberId)> SecondMemberAsync()
    {
        var subject = $"01900000-0000-7000-8000-00000000{Random.Shared.Next(0x1000, 0xfffe):x4}";
        var member = await SeedCallerMembershipAsync(Factory, TenantId, subject);
        return (CreateClient(Factory, subject, TenantId, AllPermissions), member);
    }

    /// <summary>El perfil de la variante con ese seguimiento (el perfil nace por defecto al abrir el documento).</summary>
    public Task<int> SetTrackingAsync(Guid variantId, string tracking, bool tracksExpiry = false) =>
        ExecuteAsync(
            _database,
            "UPDATE wms.variant_profiles SET tracking = @t, tracks_expiry = @e WHERE variant_id = @v",
            ("t", tracking),
            ("e", tracksExpiry),
            ("v", variantId));

    public async Task SeedLotAsync(Guid variantId, string code, DateOnly? expiresOn)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IWmsProvisioner>().EnsureAsync(Tenant, ct);
        var owner = await scope.ServiceProvider.GetRequiredService<IOwnerRepository>().GetSelfAsync(Tenant, ct);
        scope.ServiceProvider.GetRequiredService<ILotRepository>()
            .Add(Lot.Create(Tenant, owner.Id.Value, variantId, code, expiresOn, null, false, DateTimeOffset.UtcNow));
        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(ct);
    }

    // --- Siembra por los mismos puertos que usa un handler ---

    /// <summary>Un documento ya <c>Closed</c> de la orden (la consumidora de Compras todavía no la marcó recibida).</summary>
    public async Task SeedClosedDocumentAsync(WmsPurchaseOrder order)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IWmsProvisioner>().EnsureAsync(Tenant, ct);
        var owner = await scope.ServiceProvider.GetRequiredService<IOwnerRepository>().GetSelfAsync(Tenant, ct);
        var now = DateTimeOffset.UtcNow;
        var document = InboundDocument.Open(
            Tenant,
            owner.Id.Value,
            WarehouseId,
            InboundSourceTypes.PurchaseOrder,
            order.Id,
            order.Number,
            order.SupplierName,
            [.. order.Lines.Select(line => new InboundLineSnapshot(line.LineId, line.VariantId, line.Code, line.Name, line.Quantity))],
            MemberId,
            now);
        document.Close(MemberId, now);
        scope.ServiceProvider.GetRequiredService<IInboundDocumentRepository>().Add(document);
        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(ct);
    }

    /// <summary>La fila de la orden en el inventario básico, en ese estado (la sumó el recibo manual, o la recepción del WMS).</summary>
    public async Task SeedStockStateAsync(Guid orderId, DocumentStockStatus status)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = Factory.Services.CreateAsyncScope();
        var state = DocumentStockState.Create(Tenant, InventoryDocumentTypes.PurchaseOrder, orderId, DateTimeOffset.UtcNow);
        state.Advance(1, status, DateTimeOffset.UtcNow);
        scope.ServiceProvider.GetRequiredService<IDocumentStockStates>().Add(state);
        await scope.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        Manager.Dispose();
        Factory.Dispose();
        await _database.DisposeAsync();
    }
}
