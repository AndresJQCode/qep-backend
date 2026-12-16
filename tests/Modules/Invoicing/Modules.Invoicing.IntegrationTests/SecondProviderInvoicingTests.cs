using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Invoicing.Application;

namespace Modules.Invoicing.IntegrationTests;

/// <summary>
/// CA-2 (spec 2026-12-15 facturas y tandas): un segundo proveedor, sólo de pruebas, recorre lo mismo que el primero contra la base real, por
/// el despachador, con el worker y el repositorio de verdad. Lo único que es de mentira es el proveedor.
/// </summary>
public sealed class SecondProviderInvoicingTests
{
    [Fact]
    public async Task IssuingThroughABatchCreatesTheInvoiceAndMarksTheOrder()
    {
        await using var setup = await Setup.CreateAsync();

        var batch = await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);

        var item = Assert.Single(batch.Items);
        Assert.Equal("Invoiced", item.Status);
        Assert.Equal("FAKE-1", item.InvoiceNumber);
        Assert.Equal(
            "fake|" + setup.Provider.ConnectionId + "|Created",
            await setup.ScalarAsync("SELECT provider_key || '|' || connection_id || '|' || status FROM invoicing.invoices"));
        Assert.Equal("fake", await setup.ScalarAsync("SELECT invoice_provider FROM quotations.orders"));
    }

    [Fact]
    public async Task ARejectionLeavesTheInvoiceRejectedAndTheOrderFree()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.Rejected(InvoiceRejection.Data, "invalid_field", null, null);

        var batch = await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);

        Assert.Equal("Failed", Assert.Single(batch.Items).Status);
        Assert.Equal(
            "Rejected|invoicing.invoice.rejected",
            await setup.ScalarAsync("SELECT status || '|' || error_code FROM invoicing.invoices"));
        Assert.Null(await setup.ScalarAsync("SELECT invoice_provider FROM quotations.orders"));
    }

    [Fact]
    public async Task NoAnswerLeavesItToConfirmWithTheSameKey()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, MayHaveLeft: true);

        var batch = await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);

        Assert.Equal("ToConfirm", Assert.Single(batch.Items).Status);
        var row = Assert.Single(await setup.InvoicesAsync());
        Assert.Equal("Pending", row.Status);
        Assert.True(row.AwaitingConfirmation);
        Assert.Equal("invoicing.invoice.timeout", row.ErrorCode);
        Assert.Equal(
            Assert.Single(setup.Provider.Sent).IdempotencyKey,
            await setup.ScalarAsync("SELECT idempotency_key FROM invoicing.invoices"));
    }

    [Fact]
    public async Task ResendingSendsTheSameBytesWithTheSameKey()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, MayHaveLeft: true);
        await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);
        setup.Provider.Answer = FakeInvoicingProvider.Created;

        var batch = await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);

        Assert.Equal("Invoiced", Assert.Single(batch.Items).Status);
        var sent = setup.Provider.Sent;
        Assert.Equal(2, sent.Count);
        Assert.Equal((sent[0].Payload, sent[0].IdempotencyKey), (sent[1].Payload, sent[1].IdempotencyKey));
        Assert.Equal("Created", Assert.Single(await setup.InvoicesAsync()).Status);
    }

    [Fact]
    public async Task PastTheProvidersWindowItIsNotResentAndAPersonResolves()
    {
        var time = new ShiftedTime();
        await using var setup = await Setup.CreateAsync(time);
        setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.Timeout, MayHaveLeft: true);
        await setup.World.RunBatchOfOneAsync(setup.Order.OrderId, time);
        time.Shift = TimeSpan.FromMinutes(61);
        setup.Provider.Answer = FakeInvoicingProvider.Created;

        var batch = await setup.World.RunBatchOfOneAsync(setup.Order.OrderId, time);

        Assert.Equal("ToConfirm", Assert.Single(batch.Items).Status);
        Assert.Single(setup.Provider.Sent);
        var row = Assert.Single(await setup.InvoicesAsync());
        Assert.Equal("Unknown", row.Status);
        Assert.False(row.CanResend);

        var resolved = await setup.World.SendAsync(
            new ResolveInvoiceCommand(setup.World.TenantId, setup.Order.OrderId, null, "exists", "FAKE-77"));

        Assert.Equal(("Created", "FAKE-77"), (resolved.Status, resolved.Number));
        Assert.Single(setup.Provider.Sent);
    }

    [Fact]
    public async Task ThePdfComesFromTheFakeProvider()
    {
        await using var setup = await Setup.CreateAsync();
        await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);
        var row = Assert.Single(await setup.InvoicesAsync());

        var pdf = await setup.World.QueryAsync(new GetInvoicePdfQuery(setup.World.TenantId, setup.Order.OrderId, row.Id));

        Assert.Equal(FakeInvoicingProvider.PdfBytes, pdf.Content);
        Assert.Equal("FAKE-1.pdf", pdf.FileName);
    }

    [Fact]
    public async Task AKeyStillInProgressAtTheProviderLeavesItToConfirm()
    {
        await using var setup = await Setup.CreateAsync();
        setup.Provider.Answer = _ => new InvoiceSendResult.NoAnswer(InvoiceNoAnswerReason.InProgress, MayHaveLeft: true);

        var batch = await setup.World.RunBatchOfOneAsync(setup.Order.OrderId);

        Assert.Equal("ToConfirm", Assert.Single(batch.Items).Status);
        var row = Assert.Single(await setup.InvoicesAsync());
        Assert.True(row.AwaitingConfirmation);
    }

    /// <summary>Un mundo con el proveedor ficticio registrado junto a Siigo, una empresa que factura con su conexión, un pedido pagado y el
    /// reloj de la prueba.</summary>
    private sealed record Setup(InvoicingWorld World, FakeInvoicingProvider Provider, PaidOrder Order) : IAsyncDisposable
    {
        public static async Task<Setup> CreateAsync(ShiftedTime? time = null)
        {
            var provider = new FakeInvoicingProvider();
            var clock = time ?? new ShiftedTime();
            var world = await InvoicingWorld.CreateAsync(configureServices: services =>
            {
                services.AddSingleton<IInvoicingProvider>(provider);
                services.Replace(ServiceDescriptor.Singleton<IClock>(clock));
            });
            await world.AssignAsync(world.CafeCompany, provider.ConnectionId, expectedVersion: 0);
            return new Setup(world, provider, await world.SeedPaidOrderAsync());
        }

        public Task<string?> ScalarAsync(string sql) => InvoicingApiHarness.ScalarAsync<string?>(World.ConnectionString, sql);

        public Task<IReadOnlyList<InvoiceDto>> InvoicesAsync() =>
            World.QueryAsync(new GetInvoicesQuery(World.TenantId, Order.OrderId));

        public ValueTask DisposeAsync() => World.DisposeAsync();
    }
}

/// <summary>El reloj de la prueba: el real corrido <see cref="Shift"/>. Es el <see cref="IClock"/> del host y el del worker, para que el
/// plazo del proveedor venza sin esperar.</summary>
internal sealed class ShiftedTime : TimeProvider, IClock
{
    public TimeSpan Shift { get; set; }

    public DateTimeOffset UtcNow => GetUtcNow();

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Shift;
}
