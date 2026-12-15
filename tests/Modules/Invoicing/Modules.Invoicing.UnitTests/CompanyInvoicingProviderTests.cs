using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

// Spec 2026-12-15 §2 y §6 (tarea 2.1): la asignación de una empresa a su proveedor de facturación y su estado.
public sealed class CompanyInvoicingProviderTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Company = Guid.CreateVersion7();
    private static readonly DateTimeOffset Created = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Later = Created.AddHours(2);

    [Fact]
    public void ANewRowInvoicesWithNobodyAtVersionZero()
    {
        var row = CompanyInvoicingProvider.Create(Tenant, Company, Created);

        Assert.Equal(Tenant, row.TenantId);
        Assert.Equal(Company, row.CompanyId);
        Assert.Null(row.ProviderKey);
        Assert.Null(row.ConnectionId);
        Assert.False(row.Invoices);
        Assert.Equal(0L, row.Version);
        Assert.Equal(Created, row.CreatedAt);
        Assert.Equal(Created, row.UpdatedAt);
    }

    [Fact]
    public void AssignSetsProviderAndConnectionAndBumpsTheVersion()
    {
        var connection = Guid.CreateVersion7();
        var row = CompanyInvoicingProvider.Create(Tenant, Company, Created);

        row.Assign("siigo", connection, Later);

        Assert.Equal("siigo", row.ProviderKey);
        Assert.Equal(connection, row.ConnectionId);
        Assert.True(row.Invoices);
        Assert.Equal(1L, row.Version);
        Assert.Equal(Created, row.CreatedAt);
        Assert.Equal(Later, row.UpdatedAt);
    }

    [Fact]
    public void ClearLeavesBothNullAndBumpsTheVersion()
    {
        var row = CompanyInvoicingProvider.Create(Tenant, Company, Created);
        row.Assign("siigo", Guid.CreateVersion7(), Created);

        row.Clear(Later);

        Assert.Null(row.ProviderKey);
        Assert.Null(row.ConnectionId);
        Assert.False(row.Invoices);
        Assert.Equal(2L, row.Version);
        Assert.Equal(Later, row.UpdatedAt);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AProviderKeyCannotBeBlank(string key)
    {
        var row = CompanyInvoicingProvider.Create(Tenant, Company, Created);

        Assert.ThrowsAny<ArgumentException>(() => row.Assign(key, Guid.CreateVersion7(), Later));
        Assert.False(row.Invoices);
        Assert.Equal(0L, row.Version);
    }

    [Fact]
    public void AConnectionCannotBeEmpty()
    {
        var row = CompanyInvoicingProvider.Create(Tenant, Company, Created);

        Assert.ThrowsAny<ArgumentException>(() => row.Assign("siigo", Guid.Empty, Later));
        Assert.False(row.Invoices);
    }

    [Theory]
    [InlineData(false, "", nameof(InvoicingStatus.NotInvoicing))]
    [InlineData(false, "Taxes", nameof(InvoicingStatus.NotInvoicing))]
    [InlineData(true, "Taxes,Sellers", nameof(InvoicingStatus.Incomplete))]
    [InlineData(true, "", nameof(InvoicingStatus.Ready))]
    public void StatusIsNotInvoicingWithoutProviderIncompleteWithMissingStepsReadyOtherwise(
        bool invoices, string missingSteps, string expected)
    {
        var steps = missingSteps.Length == 0 ? [] : missingSteps.Split(',');

        Assert.Equal(Enum.Parse<InvoicingStatus>(expected), InvoicingStatusRule.Of(invoices, steps));
    }
}
