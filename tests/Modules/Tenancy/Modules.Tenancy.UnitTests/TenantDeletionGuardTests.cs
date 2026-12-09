using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-08: con una eliminación abierta la empresa no se cambia.</summary>
public sealed class TenantDeletionGuardTests
{
    private static readonly TenantId Target = TenantId.New();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOpenDeletionBlocksChanges(bool failed)
    {
        var deletions = new InMemoryTenantDeletions();
        deletions.Seed(Target, failed);

        var error = await Assert.ThrowsAsync<TenantDomainException>(() =>
            TenantDeletionGuard.EnsureNotDeletingAsync(deletions, Target, TestContext.Current.CancellationToken));

        Assert.Equal("tenancy.tenant.deletion_in_progress", error.Code);
    }

    [Fact]
    public async Task WithoutAnOpenDeletionNothingIsBlocked()
    {
        var deletions = new InMemoryTenantDeletions();
        deletions.Seed(TenantId.New());
        deletions.Seed(Target).Complete(DateTimeOffset.UnixEpoch, new Dictionary<string, int>());

        await TenantDeletionGuard.EnsureNotDeletingAsync(deletions, Target, TestContext.Current.CancellationToken);
    }
}
