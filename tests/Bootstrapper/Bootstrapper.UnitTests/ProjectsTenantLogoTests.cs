using Modules.Quotations.Application;

namespace Bootstrapper.UnitTests;

/// <summary>El logo de la empresa para la prefactura, sobre el lector que ya usa la cotización (tarjeta 660).</summary>
public sealed class ProjectsTenantLogoTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Lookup(QuotationLogoRef? reference, byte[]? content) : IQuotationLogoLookup
    {
        public Task<QuotationLogoRef?> FindAsync(Guid tenantId, CancellationToken cancellationToken) => Task.FromResult(reference);

        public Task<byte[]?> ReadAsync(QuotationLogoRef reference, CancellationToken cancellationToken) => Task.FromResult(content);
    }

    private static readonly QuotationLogoRef Png = new(Guid.CreateVersion7(), "tenants/logo", ".png");

    [Fact]
    public async Task ALogoThatCannotBeReadIsNoLogo()
    {
        var unreadable = await new ProjectsTenantLogo(new Lookup(Png, null)).FindAsync(Guid.CreateVersion7(), Ct);
        var missing = await new ProjectsTenantLogo(new Lookup(null, [1])).FindAsync(Guid.CreateVersion7(), Ct);
        var read = await new ProjectsTenantLogo(new Lookup(Png, [1, 2])).FindAsync(Guid.CreateVersion7(), Ct);

        Assert.Null(unreadable);
        Assert.Null(missing);
        Assert.Equal("logo.png", read!.FileName);
        Assert.Equal(new byte[] { 1, 2 }, read.Content);
    }
}
