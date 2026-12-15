using System.Text.Json;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;

namespace Modules.Invoicing.UnitTests;

// La pantalla lee el estado de una factura abierta como texto (`Sending` / `ToConfirm`): el enum viaja con su nombre, con las opciones
// por defecto del serializador, sin depender de un converter global.
public sealed class InvoicingOpenInvoiceStatusTests
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(InvoicingOpenInvoiceStatus.Sending, "Sending")]
    [InlineData(InvoicingOpenInvoiceStatus.ToConfirm, "ToConfirm")]
    public void TheStatusTravelsByName(InvoicingOpenInvoiceStatus status, string expected)
    {
        var json = JsonSerializer.Serialize(new InvoicingOpenInvoice(Guid.Empty, "PED-1", status), Options);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, document.RootElement.GetProperty("status").GetString());
    }
}
