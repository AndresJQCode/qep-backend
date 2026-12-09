using BuildingBlocks.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.UnitTests;

/// <summary>Spec 2026-12-08 §2.3, <c>GET …/deletion-preview</c>.</summary>
public sealed class GetTenantDeletionPreviewHandlerTests
{
    private static readonly TenantId Operator = TenantId.New();
    private static readonly TenantId Target = TenantId.New();

    private static FixedOperatorTenantReader Reader()
    {
        var reader = new FixedOperatorTenantReader();
        reader.Snapshots[Target] = OperatorSnapshots.Of(Target, OperatorSnapshots.Signup());
        return reader;
    }

    private static Task<OperatorTenantDeletionPreviewDto> PreviewAsync(
        FixedOperatorTenantReader reader, FixedTenantPendingData pending, TenantId target, IExecutionContext context,
        params ITenantDataPurger[] purgers) =>
        new GetTenantDeletionPreviewHandler(reader, purgers, pending, context, new FixedOperatorTenant(Operator.Value))
            .HandleAsync(new GetTenantDeletionPreviewQuery(Operator, target), TestContext.Current.CancellationToken);

    private static OperatorContext CanDelete() => new(Operator, OperatorPermissions.TenantsDelete);

    [Fact]
    public async Task ThePreviewAddsPurgersPendingDataAndAccounts()
    {
        var reader = Reader();
        reader.Accounts = new TenantAccountImpact(Deleted: 2, LosingAccess: 1);
        var pending = new FixedTenantPendingData { Counts = TenantDataCounts.Zero with { Orders = 2, Customers = 1 } };

        var preview = await PreviewAsync(reader, pending, Target, CanDelete(),
            new CountingPurger(TenantDataCounts.Zero with { Files = 3 }),
            new CountingPurger(TenantDataCounts.Zero));

        Assert.Equal(
            new OperatorTenantDeletionPreviewDto(
                Invoices: 0, Orders: 2, Payments: 0, PayrollPeriods: 0, Customers: 1, Products: 0, Quotations: 0,
                Conversations: 0, Files: 3, AccountsDeleted: 2, AccountsLosingAccess: 1),
            preview);
    }

    [Fact]
    public async Task WithoutAnyDataEveryCountIsZero()
    {
        var preview = await PreviewAsync(Reader(), new FixedTenantPendingData(), Target, CanDelete());

        Assert.Equal(new OperatorTenantDeletionPreviewDto(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), preview);
    }

    [Fact]
    public async Task AMissingTargetIsNotFound()
    {
        var error = await Assert.ThrowsAsync<ResourceNotFoundException>(() =>
            PreviewAsync(Reader(), new FixedTenantPendingData(), TenantId.New(), CanDelete()));

        Assert.Equal("tenancy.tenant.not_found", error.Code);
    }

    [Fact]
    public async Task ReadingTenantsIsNotEnoughToSeeThePreview()
    {
        var reader = Reader();

        await Assert.ThrowsAsync<RequestForbiddenException>(() => PreviewAsync(
            reader, new FixedTenantPendingData(), Target, new OperatorContext(Operator, OperatorPermissions.TenantsRead)));

        Assert.Empty(reader.Asked);
    }
}
