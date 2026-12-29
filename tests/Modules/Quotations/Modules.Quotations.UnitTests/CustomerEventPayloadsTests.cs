using Modules.Quotations.Infrastructure.Messaging;

namespace Modules.Quotations.UnitTests;

/// <summary>Spec 901 §3.1: el payload de <c>customers.customer.tax-data-changed.v1</c>, leído por nombre sin referenciar Customers.</summary>
public sealed class CustomerEventPayloadsTests
{
    [Fact]
    public void ReadsTheContractPayload()
    {
        var tenantId = Guid.CreateVersion7();
        var customerId = Guid.CreateVersion7();

        var read = CustomerEventPayloads.TryReadTaxDataChanged(
            $$"""{"tenantId":"{{tenantId}}","customerId":"{{customerId}}"}""", out var changed);

        Assert.True(read);
        Assert.Equal(new CustomerTaxDataChanged(tenantId, customerId), changed);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"tenantId":"01900000-0000-7000-8000-000000000001"}""")]
    [InlineData("""{"tenantId":"x","customerId":"01900000-0000-7000-8000-000000000001"}""")]
    [InlineData("""{"tenantId":1,"customerId":2}""")]
    public void AMalformedPayloadIsRejected(string json)
    {
        Assert.False(CustomerEventPayloads.TryReadTaxDataChanged(json, out var changed));
        Assert.Null(changed);
    }
}
