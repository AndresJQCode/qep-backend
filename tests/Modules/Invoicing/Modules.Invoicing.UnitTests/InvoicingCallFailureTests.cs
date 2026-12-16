using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-16: la falla de una llamada a un Proveedor de facturación. Append-only, con cada texto recortado a su columna.</summary>
public sealed class InvoicingCallFailureTests
{
    private static InvoicingCallFailure Create(
        string providerKey = "fake",
        string method = "POST",
        string path = "v1/invoices",
        string reason = "http_400",
        string curl = "curl.exe -X POST \"https://api.example.co/v1/invoices\"",
        string? response = "{}",
        string? providerInvoiceId = null) =>
        InvoicingCallFailure.Create(
            Guid.CreateVersion7(),
            providerKey,
            Guid.CreateVersion7(),
            "Send",
            method,
            path,
            400,
            reason,
            "abc123",
            providerInvoiceId,
            curl,
            response,
            Guid.CreateVersion7(),
            "00-trace-span-01",
            new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero));

    [Fact]
    public void CreateFitsEveryTextToItsColumn()
    {
        var failure = Create(
            path: new string('p', 501),
            curl: new string('c', 30_001),
            response: new string('r', 8_001),
            providerInvoiceId: new string('i', 101));

        Assert.Equal(30_000, failure.RequestCurl.Length);
        Assert.Equal(8_000, failure.ResponseBody!.Length);
        Assert.Equal(500, failure.Path.Length);
        Assert.Equal(100, failure.ProviderInvoiceId!.Length);
        var blank = Create(method: " ", path: " ", reason: " ", response: " ");
        Assert.Equal<(string, string, string, string?)>(("?", "/", "unknown", null), (blank.Method, blank.Path, blank.Reason, blank.ResponseBody));
        Assert.Equal(7, blank.Id.Version);
    }

    [Fact]
    public void TheProviderKeyIsRequiredAndAtMostForty()
    {
        Assert.ThrowsAny<ArgumentException>(() => Create(providerKey: " "));
        Assert.ThrowsAny<ArgumentException>(() => Create(providerKey: new string('k', 41)));
        Assert.Equal("fake", Create(providerKey: "fake").ProviderKey);
    }

    [Fact]
    public void ToStringWritesNoData()
    {
        var failure = Create(curl: "curl.exe SENTINEL-CURL", response: "SENTINEL-RESPONSE");

        Assert.DoesNotContain("SENTINEL", failure.ToString(), StringComparison.Ordinal);
    }
}
