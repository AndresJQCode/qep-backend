using System.Data.Common;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>OrderRepository.WithAggregate</c> carga el pedido con tres colecciones (líneas, partes y comprobantes). En una sola consulta
/// eso es el producto cartesiano de las tres; con <c>AsSplitQuery</c> son cinco comandos (el pedido y una por colección, retenciones incluidas) y el
/// agregado que vuelve es el mismo. Host propio: el contador es un interceptor del <see cref="QuotationsDbContext"/>, y el host
/// compartido de una clase no lo tiene.
/// </summary>
public sealed class OrderRepositorySplitQueryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task FindByIdLoadsTheWholeAggregateWithOneQueryPerCollection()
    {
        await using var database = await StartDatabaseAsync();
        using var apiFactory = new QepApiFactory(database.GetConnectionString());
        var (tenantId, _, client) = await RegisterTenantAsync(apiFactory, ManagerPermissions);
        using var _ = client;
        var clientId = await CreateActiveCustomerAsync(client, tenantId);
        var productId = await CreateProductWithScalesAsync(client, tenantId);
        var home = (await EnsureCityIdsInTwoDepartmentsAsync(client)).First;
        var billing = new QuotationPartyRequest(
            "Otra persona", "1020304050", "3001234567", "otra@correo.co", "Calle 1 # 2-3", home.DepartmentId, home.CityId,
            PersonType: "Natural", IdentificationType: "CE", Country: "CO");
        var quotation = await CreateSentQuotationAsync(
            client, apiFactory, tenantId, clientId, productId,
            parties: new QuotationPartiesRequest(billing, null, BillingWithRetention: false, BillingVatSurplus: false));
        var converted = await client.PostAsJsonAsync(
            $"{QuotationsUrl(tenantId)}/{quotation.Id}/order", new ConvertQuotationToOrderRequest(null, []), Ct);
        converted.EnsureSuccessStatusCode();
        var created = await converted.Content.ReadFromJsonAsync<OrderDetailResponse>(Ct);
        Assert.NotNull(created);
        Assert.NotEmpty(created.Items);
        Assert.NotEmpty(created.Order.Parties);

        var counter = new CommandCounter();
        using var countingFactory = new QepApiFactory(database.GetConnectionString(), hostedServices: false)
            .WithWebHostBuilder(builder => builder.ConfigureServices(
                services => services.ConfigureDbContext<QuotationsDbContext>(options => options.AddInterceptors(counter))));
        await using var scope = countingFactory.Services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOrderRepository>();

        counter.Active = true;
        var order = await repository.FindByIdAsync(tenantId, new OrderId(created.Order.Id), Ct);
        counter.Active = false;

        // Cinco: el pedido, las tres colecciones del Include y la colección propia de retenciones (OwnsMany, que EF carga sola).
        Assert.Equal(5, counter.Count);
        Assert.NotNull(order);
        Assert.Equal(
            created.Items.Select(item => item.Id).Order(),
            order.Items.Select(item => item.Id.Value).Order());
        Assert.Equal(
            created.Order.Parties.Select(party => (party.Id, party.Role)).Order(),
            order.Parties.Select(party => (party.Id.Value, party.Role.ToString())).Order());
        Assert.Equal(created.Order.PaymentProofs.Count, order.PaymentProofs.Count);
    }

    /// <summary>Cuenta los comandos que el <see cref="QuotationsDbContext"/> manda a la base mientras <see cref="Active"/> está
    /// prendido en el flujo que llama (AsyncLocal: los workers del host también usan ese contexto).</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private readonly AsyncLocal<bool> _active = new();
        private int _count;

        public bool Active
        {
            get => _active.Value;
            set => _active.Value = value;
        }

        public int Count => Volatile.Read(ref _count);

        private void Hit()
        {
            if (Active)
            {
                Interlocked.Increment(ref _count);
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Hit();
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Hit();
            return base.ReaderExecuting(command, eventData, result);
        }
    }
}
