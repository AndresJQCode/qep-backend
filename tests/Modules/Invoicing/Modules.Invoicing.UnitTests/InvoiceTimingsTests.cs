using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

/// <summary>Spec 2026-12-15 §2, «Plazos por proveedor»: la factura guarda los plazos del proveedor con que nació y sus métodos los leen
/// de la fila, no de una constante del módulo.</summary>
public sealed class InvoiceTimingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static Invoice NewPending(InvoiceTimings timings, string providerKey = "fake") =>
        Invoice.PendingFor(
            Guid.CreateVersion7(), Guid.CreateVersion7(), providerKey, Guid.CreateVersion7(), Guid.CreateVersion7(),
            InvoiceKind.Order, """{"a":1}""", 7, Guid.CreateVersion7(), Now, timings);

    [Fact]
    public void TheResendWindowIsTheOneTheRowWasBornWith()
    {
        var shortWindow = NewPending(new InvoiceTimings(TimeSpan.FromHours(1), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)));
        var longWindow = NewPending(new InvoiceTimings(TimeSpan.FromHours(24), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(10)));
        var afterTheShortWindow = Now.AddHours(1).AddMinutes(1);

        Assert.False(shortWindow.CanResend(afterTheShortWindow));
        Assert.True(shortWindow.OffersResolution(afterTheShortWindow));
        Assert.True(longWindow.CanResend(afterTheShortWindow));
        Assert.False(longWindow.OffersResolution(afterTheShortWindow));

        // Una hora exacta todavía se reenvía: el plazo se vence después, no al cumplirse.
        Assert.True(shortWindow.CanResend(Now.AddHours(1)));
    }

    [Fact]
    public void TheSendLeaseAndTheMissingDelayAreTheRows()
    {
        var invoice = NewPending(new InvoiceTimings(TimeSpan.FromHours(24), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(3)));

        invoice.BeginSend(Now);

        Assert.True(invoice.IsBeingSent(Now.AddMinutes(1)));
        Assert.False(invoice.IsBeingSent(Now.AddMinutes(2)));

        // El envío salió y no hubo respuesta: «no existe» se acepta tres minutos después de ese último envío.
        invoice.MarkUnanswered(InvoicingErrorCodes.InvoiceTimeout, null, Now.AddMinutes(1));

        Assert.Equal(Now.AddMinutes(4), invoice.MissingAvailableAt(Now.AddMinutes(2)));
        Assert.Null(invoice.MissingAvailableAt(Now.AddMinutes(4)));
    }

    [Fact]
    public void ARowKeepsTheProviderAndTheTimingsItWasBornWith()
    {
        var timings = new InvoiceTimings(TimeSpan.FromHours(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(7));

        var invoice = NewPending(timings, providerKey: "another");

        Assert.Equal("another", invoice.ProviderKey);
        Assert.Equal(
            (TimeSpan.FromHours(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(7)),
            (invoice.StaleAfter, invoice.SendLease, invoice.MissingResolutionDelay));
    }

    [Theory]
    [InlineData(0, 8, 10)]
    [InlineData(24, 0, 10)]
    [InlineData(24, 8, -1)]
    public void ATimingThatIsNotPositiveIsRefused(int hours, int leaseMinutes, int missingMinutes) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NewPending(new InvoiceTimings(TimeSpan.FromHours(hours), TimeSpan.FromMinutes(leaseMinutes), TimeSpan.FromMinutes(missingMinutes))));

    [Fact]
    public void AProviderKeyLongerThanTheColumnIsRefused() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => NewPending(InvoiceFixtures.Timings, new string('p', Invoice.ProviderKeyMaxLength + 1)));
}
