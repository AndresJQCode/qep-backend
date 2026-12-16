using BuildingBlocks.Application;
using Modules.Siigo.Application;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Domain;
using static Modules.Siigo.UnitTests.InvoiceTestData;

namespace Modules.Siigo.UnitTests;

/// <summary>
/// Tarjeta 520 (CA-1): el orden con que la disponibilidad y la vista previa miran las precondiciones es el de la emisión: pedido, empresa,
/// conexión y sólo después lo que decide el proveedor (la moneda). Los bordes son los puertos hacia Quotations y Facturación electrónica.
/// </summary>
public sealed class SiigoInvoiceTargetTests
{
    private static readonly Guid TenantId = Guid.Parse("0193a1b2-000a-7000-8000-00000000000a");
    private static readonly Guid ConnectionId = Guid.Parse("0193a1b2-0009-7000-8000-000000000009");

    [Theory]
    [InlineData("missingOrder", "order.order.not_found")]
    [InlineData("noCompany", "siigo.invoice.no_company")]
    [InlineData("noConnection", "siigo.invoice.no_connection")]
    public async Task TheCompanyAndItsConnectionAreCheckedBeforeTheCurrency(string shape, string expected)
    {
        var input = Order() with { Currency = "USD" };
        if (shape == "noCompany")
        {
            input = input with { CompanyId = null };
        }

        var orders = new Orders(shape == "missingOrder" ? null : input);
        var assignments = new Assignments(shape == "noConnection" ? null : ConnectionId);

        var failure = await Record.ExceptionAsync(
            () => SiigoInvoiceSupport.ResolveTargetAsync(orders, assignments, TenantId, input.OrderId, CancellationToken.None));

        var code = failure switch
        {
            ResourceNotFoundException notFound => notFound.Code,
            SiigoDomainException domain => domain.Code,
            _ => failure?.GetType().Name,
        };
        Assert.Equal(expected, code);
    }

    [Fact]
    public async Task WithCompanyAndConnectionTheTargetSaysWhichConnectionWithoutLookingAtTheCurrency()
    {
        var input = Order() with { Currency = "USD" };

        var target = await SiigoInvoiceSupport.ResolveTargetAsync(
            new Orders(input), new Assignments(ConnectionId), TenantId, input.OrderId, CancellationToken.None);

        Assert.Equal((input.OrderId, ConnectionId), (target.Input.OrderId, target.ConnectionId));
    }

    [Theory]
    [InlineData(SiigoPreparationRefusal.CurrencyUnsupported, "siigo.invoice.currency_unsupported")]
    [InlineData(SiigoPreparationRefusal.NotConfigured, "siigo.invoice.no_connection")]
    public void EveryRefusalHasTheCodeTheIssueGives(SiigoPreparationRefusal reason, string expected) =>
        Assert.Equal(expected, SiigoInvoiceSupport.Refuse(reason).Code);

    private sealed class Orders(SiigoInvoiceInput? input) : ISiigoOrderSource
    {
        public Task<SiigoInvoiceInput?> GetAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => Task.FromResult(input);

        public Task<long?> GetVersionAsync(Guid tenantId, Guid orderId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task MarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, string siigoInvoiceId, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> IsMarkedInvoicedAsync(Guid tenantId, Guid orderId, string number, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> UnmarkInvoicedAsync(
            Guid tenantId, Guid orderId, string number, Guid memberId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, SiigoOrderLabel>> ListLabelsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> orderIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class Assignments(Guid? connectionId) : ISiigoCompanyAssignments
    {
        public Task<Guid?> FindConnectionOfCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
            Task.FromResult(connectionId);

        public Task<SiigoCompanyAssignmentOutcome> AssignAsync(
            Guid tenantId, Guid actorId, Guid connectionId, Guid companyId, long expectedSettingsVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
