using System.Text.Json;
using Modules.Wms.Application;

namespace Modules.Wms.UnitTests.Inbound;

public sealed class ReceiptConfirmationDtoTests
{
    [Fact]
    public void AConfirmationStoredBeforeT3bReadsWithNoHandlingUnits()
    {
        // Un recibo guardado antes de T3b no trae handlingUnits: se lee como lista vacía, no nula.
        const string stored = """
            {"receiptId":"01900000-0000-7000-8000-000000000001","version":2,"batchId":null,"incidentIds":[]}
            """;

        var dto = JsonSerializer.Deserialize<ReceiptConfirmationDto>(stored, JsonSerializerOptions.Web)!;

        Assert.NotNull(dto.HandlingUnits);
        Assert.Empty(dto.HandlingUnits);
    }
}
