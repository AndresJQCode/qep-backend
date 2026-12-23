using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Bootstrapper.Authentication;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Modules.Catalog.Application;
using Modules.Companies.Application;
using Modules.Customers.Application;
using Modules.Invoicing.Application;
using Modules.Quotations.Application;
using Modules.Invoicing.Infrastructure.Batches;
using static Modules.Invoicing.IntegrationTests.InvoicingApiHarness;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>Un pedido pagado de <c>«Café La Montaña SAS»</c> y lo que hace falta para mandarlo a facturar por el despachador. Se siembra por
/// las APIs de cada módulo, con datos inventados.</summary>
internal sealed record PaidOrder(Guid OrderId, Guid VariantId, CompanyAccount Company, Guid ClientId);

/// <summary>La cuenta de cobro en COP de la empresa, la que el pedido congela.</summary>
internal sealed record CompanyAccount(Guid Id, string BankName, string AccountNumber);

internal static class InvoicingOrderSeed
{
    public const string ProductCode = "SKU-100";

    private static readonly string[] OrderPermissions =
    [
        CatalogPermissions.ProductRead,
        CatalogPermissions.ProductManage,
        CatalogPermissions.TaxRateRead,
        CatalogPermissions.TaxRateManage,
        CompaniesPermissions.CompanyRead,
        OrdersPermissions.OrderRead,
        OrdersPermissions.OrderManage,
        OrdersPermissions.OrderApprove,
        OrdersPermissions.OrderInvoice,
        CustomersPermissions.CustomerRead,
        CustomersPermissions.CustomerManage,
        CustomersPermissions.ClassificationRead,
        CustomersPermissions.ClassificationManage,
    ];

    /// <summary>Un producto con IVA del 19 %, un cliente y un pedido manual de 3 unidades marcado como pagado, cobrado a la cuenta de la
    /// empresa del café.</summary>
    public static async Task<PaidOrder> SeedPaidOrderAsync(this InvoicingWorld world)
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = world.ClientWith(OrderPermissions);
        var route = $"/api/v1/tenants/{world.TenantId}";

        var account = await AccountOfAsync(client, route, world.CafeCompany);

        var taxRate = await ReadAsync(await client.PostAsJsonAsync($"{route}/catalog/tax-rates", new { name = "IVA 19%", percentage = 19m }, ct));
        var product = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/catalog/products",
            new
            {
                name = "Aceite esencial",
                taxRateId = taxRate.GetProperty("id").GetGuid(),
                variants = new[]
                {
                    new
                    {
                        code = ProductCode,
                        pricing = new
                        {
                            prices = new Dictionary<string, decimal> { ["COP"] = 11_900m },
                            scales = new object[] { new { fromUnit = 1, toUnit = 999_999, discount = 0m, restriction = "multiple", multiple = 1 } },
                            packagingUnits = Array.Empty<int>(),
                        },
                    },
                },
            },
            ct));
        var variantId = product.GetProperty("id").GetGuid();

        var classification = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/customers/classifications", new { name = "Mediano", prefix = "MED" }, ct));
        var customer = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/customers",
            new
            {
                name = "Verde Esencial S.A.S.",
                identificationType = "NIT",
                identificationNumber = "900.555.444-1",
                phone = "310 935 2187",
                email = "compras@verde.example.co",
                address = "Calle 10 # 45-12",
                country = "CO",
                personType = "Juridica",
                cityId = await AnyCityIdAsync(client),
                classificationId = classification.GetProperty("id").GetGuid(),
                withRetention = false,
                vatSurplus = false,
                withholdingTaxRateIds = Array.Empty<Guid>(),
            },
            ct));

        var clientId = customer.GetProperty("id").GetGuid();
        var orderId = await PayOrderAsync(client, route, clientId, account, variantId);
        return new PaidOrder(orderId, variantId, account, clientId);
    }

    /// <summary>Otro pedido pagado, el de la empresa <paramref name="companyId"/>, con el mismo producto y cliente de
    /// <paramref name="sameCatalogAs"/>: el código de producto y el NIT del cliente no se pueden repetir.</summary>
    public static async Task<PaidOrder> SeedPaidOrderAsync(this InvoicingWorld world, Guid companyId, PaidOrder sameCatalogAs)
    {
        using var client = world.ClientWith(OrderPermissions);
        var route = $"/api/v1/tenants/{world.TenantId}";
        var account = await AccountOfAsync(client, route, companyId);
        var orderId = await PayOrderAsync(client, route, sameCatalogAs.ClientId, account, sameCatalogAs.VariantId);
        return new PaidOrder(orderId, sameCatalogAs.VariantId, account, sameCatalogAs.ClientId);
    }

    private static async Task<CompanyAccount> AccountOfAsync(HttpClient client, string route, Guid companyId)
    {
        var company = await ReadAsync(await client.GetAsync($"{route}/companies/{companyId}", TestContext.Current.CancellationToken));
        var bank = company.GetProperty("bankAccounts")[0];
        return new CompanyAccount(companyId, bank.GetProperty("bankName").GetString()!, bank.GetProperty("accountNumber").GetString()!);
    }

    private static async Task<Guid> PayOrderAsync(
        HttpClient client, string route, Guid clientId, CompanyAccount account, Guid variantId)
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await ReadAsync(await client.PostAsJsonAsync(
            $"{route}/orders",
            new
            {
                clientId,
                paymentMethod = "Transferencia",
                notes = "Pedido de prueba",
                isRetail = false,
                billingAccount = new { companyId = account.Id, bankName = account.BankName, accountNumber = account.AccountNumber, currency = "COP" },
                items = new[] { new { variantId, quantity = 3m } },
                paymentProofs = Array.Empty<object>(),
            },
            ct));
        var orderId = created.GetProperty("order").GetProperty("id").GetGuid();
        await EnsureSuccessAsync(await client.PostAsync($"{route}/orders/{orderId}/mark-paid", null, ct));
        return orderId;
    }

    /// <summary>Corre el caso de uso como el titular del tenant con <c>invoicing.invoice.issue</c>, por el despachador: el mismo camino que
    /// las rutas, que esta rebanada no tiene.</summary>
    public static async Task<T> SendAsync<T>(this InvoicingWorld world, ICommand<T> command)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        SignIn(scope.ServiceProvider, world);
        return await scope.ServiceProvider.GetRequiredService<IRequestDispatcher>().SendAsync(command, TestContext.Current.CancellationToken);
    }

    public static async Task<T> QueryAsync<T>(this InvoicingWorld world, IQuery<T> query)
    {
        await using var scope = world.Factory.Services.CreateAsyncScope();
        SignIn(scope.ServiceProvider, world);
        return await scope.ServiceProvider.GetRequiredService<IRequestDispatcher>().QueryAsync(query, TestContext.Current.CancellationToken);
    }

    /// <summary>Una tanda del pedido y una pasada del worker: la tanda como la pantalla la lee. El worker usa el reloj de la prueba.</summary>
    public static async Task<InvoiceBatchDto> RunBatchOfOneAsync(this InvoicingWorld world, Guid orderId, TimeProvider? time = null)
    {
        var created = await world.SendAsync(new CreateInvoiceBatchCommand(world.TenantId, [orderId]));
        var worker = ActivatorUtilities.CreateInstance<InvoiceBatchWorker>(world.Factory.Services, time ?? TimeProvider.System);
        await worker.DrainAsync(TestContext.Current.CancellationToken);
        var batch = await world.QueryAsync(new GetInvoiceBatchQuery(world.TenantId, created.Id));
        // Una excepción que el ejecutor no traduce la traga el worker y deja la tanda abierta: sin esto la prueba seguiría como si nada.
        Assert.Equal("Finished", batch.Status);
        return batch;
    }

    private static void SignIn(IServiceProvider services, InvoicingWorld world) =>
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(QepClaimTypes.SubjectId, world.OwnerUserId.ToString()),
                    new Claim(QepClaimTypes.TenantId, world.TenantId.ToString()),
                    new Claim(QepClaimTypes.Permission, InvoicingPermissions.InvoiceIssue),
                ],
                "test")),
        };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        await EnsureSuccessAsync(response);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
    }
}
