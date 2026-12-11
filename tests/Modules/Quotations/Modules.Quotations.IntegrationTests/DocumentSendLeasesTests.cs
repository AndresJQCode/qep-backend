using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Spec 2026-12-11 §2 (Bloque 2): el lease del envío contra la base real. Es lo que hace que dos «Enviar» del mismo documento a la vez
/// mande un solo mensaje, así que lo que cuenta es lo que el SQL hace con la carrera y con el vencimiento.
/// </summary>
public sealed class DocumentSendLeasesTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private static readonly TimeSpan Alive = TimeSpan.FromMinutes(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ASecondAcquireWhileTheFirstIsAliveGetsNothing()
    {
        await using var scope = await ScopeAsync();
        var leases = scope.ServiceProvider.GetRequiredService<IDocumentSendLeases>();
        var tenantId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();

        var first = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, Alive, Ct);
        var second = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, Alive, Ct);

        Assert.NotNull(first);
        Assert.Null(second);
    }

    [Fact]
    public async Task AReleasedLeaseCanBeTakenAgain()
    {
        await using var scope = await ScopeAsync();
        var leases = scope.ServiceProvider.GetRequiredService<IDocumentSendLeases>();
        var tenantId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();
        var first = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Order, documentId, Alive, Ct);

        await leases.ReleaseAsync(tenantId, SendLeaseDocument.Order, documentId, first!.Value, Ct);
        var again = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Order, documentId, Alive, Ct);

        Assert.NotNull(again);
    }

    [Fact]
    public async Task AnExpiredLeaseCanBeTakenAgain()
    {
        await using var scope = await ScopeAsync();
        var leases = scope.ServiceProvider.GetRequiredService<IDocumentSendLeases>();
        var tenantId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();
        Assert.NotNull(await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, TimeSpan.FromMilliseconds(1), Ct));
        await Task.Delay(100, Ct);

        var again = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, Alive, Ct);

        Assert.NotNull(again);
    }

    [Fact]
    public async Task ReleasingWithAnotherTokenLeavesTheLease()
    {
        await using var scope = await ScopeAsync();
        var leases = scope.ServiceProvider.GetRequiredService<IDocumentSendLeases>();
        var tenantId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();
        var taken = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, Alive, Ct);

        await leases.ReleaseAsync(tenantId, SendLeaseDocument.Quotation, documentId, taken!.Value.AddMinutes(-1), Ct);

        Assert.Null(await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, Alive, Ct));
    }

    [Fact]
    public async Task LeasesAreSeparatedByTenantAndKind()
    {
        await using var scope = await ScopeAsync();
        var leases = scope.ServiceProvider.GetRequiredService<IDocumentSendLeases>();
        var tenantId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();

        var quotation = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Quotation, documentId, Alive, Ct);
        var order = await leases.TryAcquireAsync(tenantId, SendLeaseDocument.Order, documentId, Alive, Ct);
        var otherTenant = await leases.TryAcquireAsync(Guid.CreateVersion7(), SendLeaseDocument.Quotation, documentId, Alive, Ct);

        Assert.NotNull(quotation);
        Assert.NotNull(order);
        Assert.NotNull(otherTenant);
    }

    private async Task<AsyncServiceScope> ScopeAsync()
    {
        var factory = await sharedHost.StartTestAsync();
        return factory.Services.CreateAsyncScope();
    }
}
