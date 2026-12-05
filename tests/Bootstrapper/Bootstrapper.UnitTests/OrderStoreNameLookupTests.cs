using System.Text;
using Modules.Integrations.Application;
using Modules.Integrations.Domain;
using Modules.Quotations.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Spec 2026-12-05 §3.4: <c>storeName</c> de la fila de pedidos. Para un pedido de Shopify, la tienda sale del prefijo de su clave
/// externa (<c>"{shopId}:{shopifyOrderId}"</c>) y el nombre, de la conexión de Integrations del tenant con ese <c>shopId</c>:
/// <c>shopName</c> o, sin él, el nombre de la conexión (como <c>GetShopifyInstall</c>). Una clave sin tienda resoluble no aparece.
/// </summary>
public sealed class OrderStoreNameLookupTests
{
    private static readonly Guid TenantId = Guid.Parse("01900000-0000-7000-8000-00000000a001");
    private static readonly Guid OtherTenantId = Guid.Parse("01900000-0000-7000-8000-00000000a002");
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheShopNameOfTheConnectionIsTheStoreName()
    {
        var lookup = Lookup(Connection(TenantId, "954889", name: "Conexión principal", shopName: "Mi Tienda"));

        var names = await lookup.FindAsync(TenantId, OrderSource.Shopify, ["954889:5550000000001", "954889:5550000000002"], Ct);

        Assert.Equal(
            new Dictionary<string, string> { ["954889:5550000000001"] = "Mi Tienda", ["954889:5550000000002"] = "Mi Tienda" },
            names);
    }

    [Fact]
    public async Task WithoutShopNameTheConnectionNameIsTheStoreName()
    {
        var lookup = Lookup(Connection(TenantId, "954889", name: "Conexión principal", shopName: null));

        var names = await lookup.FindAsync(TenantId, OrderSource.Shopify, ["954889:5550000000001"], Ct);

        Assert.Equal("Conexión principal", Assert.Single(names).Value);
    }

    [Fact]
    public async Task EachKeyTakesTheStoreOfItsOwnShopId()
    {
        var lookup = Lookup(
            Connection(TenantId, "954889", name: "A", shopName: "Tienda A"),
            Connection(TenantId, "111222", name: "B", shopName: "Tienda B"));

        var names = await lookup.FindAsync(TenantId, OrderSource.Shopify, ["954889:1", "111222:2"], Ct);

        Assert.Equal(new Dictionary<string, string> { ["954889:1"] = "Tienda A", ["111222:2"] = "Tienda B" }, names);
    }

    // Aislamiento de tenant en las dos capas: aunque el repositorio devolviera conexiones de otro tenant, el adaptador no las usa.
    [Fact]
    public async Task AConnectionOfAnotherTenantWithTheSameShopIdIsNeverUsed()
    {
        var other = Connection(OtherTenantId, "954889", name: "Ajena", shopName: "Tienda ajena");
        var names = await new OrderStoreNameLookup(new EveryTenantConnections(other))
            .FindAsync(TenantId, OrderSource.Shopify, ["954889:5550000000001"], Ct);

        Assert.Empty(names);
        Assert.Empty(await Lookup(other).FindAsync(TenantId, OrderSource.Shopify, ["954889:5550000000001"], Ct));
    }

    // Reenlace: la conexión vieja pausada y la nueva activa tienen el mismo shopId. Gana la activa aunque sea más vieja.
    [Fact]
    public async Task OfTwoConnectionsWithTheSameShopIdTheActiveOneWins()
    {
        var active = Connection(TenantId, "954889", name: "Activa", shopName: "Tienda activa", createdAt: Now.AddDays(-10));
        var paused = Connection(TenantId, "954889", name: "Pausada", shopName: "Tienda pausada", createdAt: Now.AddDays(-1));
        paused.Pause(Now);

        var names = await Lookup(paused, active).FindAsync(TenantId, OrderSource.Shopify, ["954889:1"], Ct);

        Assert.Equal("Tienda activa", Assert.Single(names).Value);
    }

    [Fact]
    public async Task OfTwoActiveConnectionsWithTheSameShopIdTheNewestWins()
    {
        var older = Connection(TenantId, "954889", name: "Vieja", shopName: "Tienda vieja", createdAt: Now.AddDays(-10));
        var newer = Connection(TenantId, "954889", name: "Nueva", shopName: "Tienda nueva", createdAt: Now.AddDays(-1));

        Assert.Equal(
            "Tienda nueva",
            Assert.Single(await Lookup(older, newer).FindAsync(TenantId, OrderSource.Shopify, ["954889:1"], Ct)).Value);
        Assert.Equal(
            "Tienda nueva",
            Assert.Single(await Lookup(newer, older).FindAsync(TenantId, OrderSource.Shopify, ["954889:1"], Ct)).Value);
    }

    [Theory]
    [InlineData(OrderSource.Manual)]
    [InlineData(OrderSource.Quotation)]
    [InlineData(OrderSource.Store)]
    [InlineData(OrderSource.Wholesale)]
    public async Task AnotherSourceResolvesNothing(OrderSource source)
    {
        var repository = new CountingConnections(Connection(TenantId, "954889", name: "A", shopName: "Tienda A"));

        var names = await new OrderStoreNameLookup(repository).FindAsync(TenantId, source, ["954889:1"], Ct);

        Assert.Empty(names);
        Assert.Equal(0, repository.Lists);
    }

    // Una clave sin ':', sin tienda, sin id de pedido o con un shopId que ninguna conexión tiene no aparece, y no lanza.
    [Fact]
    public async Task AKeyWithoutAStoreDoesNotAppear()
    {
        var lookup = Lookup(Connection(TenantId, "954889", name: "A", shopName: "Tienda A"));

        var names = await lookup.FindAsync(
            TenantId, OrderSource.Shopify, ["sin-dos-puntos", "777:1", ":1", "954889:", "954889:2"], Ct);

        Assert.Equal(new Dictionary<string, string> { ["954889:2"] = "Tienda A" }, names);
    }

    [Fact]
    public async Task NoKeysDoNotReadTheConnections()
    {
        var repository = new CountingConnections(Connection(TenantId, "954889", name: "A", shopName: "Tienda A"));

        Assert.Empty(await new OrderStoreNameLookup(repository).FindAsync(TenantId, OrderSource.Shopify, [], Ct));
        Assert.Equal(0, repository.Lists);
    }

    private static OrderStoreNameLookup Lookup(params IntegrationConnection[] connections) =>
        new(new FakeConnectionRepository(connections));

    private static IntegrationConnection Connection(
        Guid tenantId, string shopId, string name, string? shopName, DateTimeOffset? createdAt = null)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ShopifyFieldKeys.ShopDomain] = $"tienda-{shopId}.myshopify.com",
            [ShopifyFieldKeys.ShopId] = shopId,
        };
        if (shopName is not null)
        {
            fields[ShopifyFieldKeys.ShopName] = shopName;
        }

        return IntegrationConnection.Create(
            IntegrationProviders.Shopify,
            tenantId,
            name,
            fields,
            new Dictionary<string, string>(StringComparer.Ordinal) { [ShopifyFieldKeys.AccessToken] = "shpat_TEST_token" },
            (connectionId, fieldKey, plaintext) => new ProtectedSecret("k1", Encoding.UTF8.GetBytes(plaintext)),
            Guid.CreateVersion7(),
            createdAt ?? Now);
    }

    /// <summary>Un repositorio que, contra su contrato, no filtra por tenant: para ver que el adaptador filtra igual.</summary>
    private sealed class EveryTenantConnections(params IntegrationConnection[] connections) : IIntegrationConnectionRepository
    {
        public Task<IntegrationConnection?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<IntegrationConnection>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IntegrationConnection>>(connections);

        public Task<int> CountAsync(Guid tenantId, string providerKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(IntegrationConnection connection) => throw new NotSupportedException();

        public void Remove(IntegrationConnection connection) => throw new NotSupportedException();
    }

    private sealed class CountingConnections(params IntegrationConnection[] connections) : IIntegrationConnectionRepository
    {
        public int Lists { get; private set; }

        public Task<IntegrationConnection?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<IntegrationConnection>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Lists++;
            return Task.FromResult<IReadOnlyList<IntegrationConnection>>([.. connections.Where(c => c.TenantId == tenantId)]);
        }

        public Task<int> CountAsync(Guid tenantId, string providerKey, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void Add(IntegrationConnection connection) => throw new NotSupportedException();

        public void Remove(IntegrationConnection connection) => throw new NotSupportedException();
    }
}
