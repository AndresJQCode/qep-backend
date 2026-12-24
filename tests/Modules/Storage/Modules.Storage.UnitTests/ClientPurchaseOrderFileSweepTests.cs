using Microsoft.Extensions.Logging.Abstractions;
using Modules.Storage.Application;
using Modules.Storage.Domain;
using Modules.Storage.Infrastructure.UnreferencedFiles;

namespace Modules.Storage.UnitTests;

/// <summary>Tarjeta 664: el barrido suelta el archivo de una orden de compra del cliente que ninguna orden nombra, pasadas 24 horas. Borra
/// lógico, como los de plantillas y chatbots.</summary>
public sealed class ClientPurchaseOrderFileSweepTests
{
    private static readonly Guid TenantA = Guid.CreateVersion7();
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 3, 0, 0, TimeSpan.Zero);

    private readonly FakeUnreferencedFiles _files = new();
    private readonly FakeFileReferences _references = new();
    private readonly FailingPublicObjectStorage _publicStorage = new();
    private readonly SweepAuditPublisher _audit = new();
    private readonly FakeDeletionState _deletions = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OnlyAnUnnamedFileOlderThanADayIsReleased()
    {
        var unnamed = _files.Seed(TenantA, FileOwnerType.ClientPurchaseOrder, Now.AddDays(-2));
        var named = _files.Seed(TenantA, FileOwnerType.ClientPurchaseOrder, Now.AddDays(-2));
        var recent = _files.Seed(TenantA, FileOwnerType.ClientPurchaseOrder, Now.AddHours(-23));
        _references.Reference(TenantA, named.Id.Value);
        var releaser = new UnreferencedFileReleaser(
            _files,
            new FilePublication(_publicStorage, new FixedClock(Now)),
            new FileObjectPurge(new UntouchableObjectStorage(), new FilePublication(_publicStorage, new FixedClock(Now))),
            _audit,
            NullLogger<UnreferencedFileReleaser>.Instance);

        var released = await new ClientPurchaseOrderFileSweep(
            _files, _references, releaser, _deletions, NullLogger<ClientPurchaseOrderFileSweep>.Instance).SweepAsync(Now, Ct);

        Assert.Equal(1, released);
        Assert.Equal(FileResourceStatus.Deleted, unnamed.Status);
        Assert.Equal(FileResourceStatus.Available, named.Status);
        Assert.Equal(FileResourceStatus.Available, recent.Status);
        var audit = Assert.Single(_audit.Entries);
        Assert.Equal(("storage.file.deleted", "client_purchase_order_file_unreferenced"), (audit.Action, audit.Outcome));
    }
}
