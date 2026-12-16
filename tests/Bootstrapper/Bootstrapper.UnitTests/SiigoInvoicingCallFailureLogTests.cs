using Modules.Invoicing.Application;
using Modules.Siigo.Application;
using Modules.Siigo.Domain;

namespace Bootstrapper.UnitTests;

/// <summary>Spec 2026-12-16: la falla que reporta el cliente de Siigo entra al registro de Facturación electrónica como de Siigo.</summary>
public sealed class SiigoInvoicingCallFailureLogTests
{
    private sealed class RecordingLog : IInvoicingCallFailureLog
    {
        public List<InvoicingCallFailureReport> Reports { get; } = [];

        public Task RecordAsync(InvoicingCallFailureReport report, CancellationToken cancellationToken)
        {
            Reports.Add(report);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ASiigoFailureIsRecordedAsSiigoWithTheNameOfItsOperation()
    {
        var log = new RecordingLog();
        var connection = Guid.CreateVersion7();

        await new SiigoInvoicingCallFailureLog(log).RecordAsync(
            new SiigoCallFailureReport(
                connection, SiigoCallOperation.InvoiceStamp, "POST", "v1/invoices/sid-9/stamp/send", 400, "http_400", "abc123", "sid-9",
                "curl.exe", "{}"),
            CancellationToken.None);

        Assert.Equal(
            new InvoicingCallFailureReport(
                "siigo", connection, "InvoiceStamp", "POST", "v1/invoices/sid-9/stamp/send", 400, "http_400", "abc123", "sid-9",
                "curl.exe", "{}"),
            Assert.Single(log.Reports));
    }
}
