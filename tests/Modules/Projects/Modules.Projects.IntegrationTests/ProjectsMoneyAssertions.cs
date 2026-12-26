using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Lo que comparten las pruebas que afirman que una respuesta no trae dinero: ni los montos de la siembra ni las propiedades que
/// cada ruta tiene prohibidas.</summary>
internal static class ProjectsMoneyAssertions
{
    /// <summary>Una tarifa por hora que nada más trae: si una lectura la copiara de la cotización, la prueba la vería.</summary>
    public const decimal TrapRate = 8765432m;

    /// <summary>Los montos de <see cref="ApproveWithBillingAsync"/> con sus trampas.</summary>
    public static readonly IReadOnlyList<decimal> SeedAmounts =
    [
        4000000m, 3000000m, 1000000m, 570000m, 4570000m, 5000000m, 950000m, 5950000m, 2000000m, 380000m, 2380000m, 500000m, 95000m,
        595000m, 12500000m, TrapMilestoneAmount, TrapRate,
    ];

    // La moneda del anticipo (tarjeta 702) viaja sólo dentro de advanceHold y, sin projects.billing.manage, en null: en cualquier otro sitio
    // sigue prohibida.
    public static void AssertNoMoney(JsonElement element, string[] forbiddenProperties, string where, bool insideHold = false)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var nullHoldCurrency = insideHold && property.Name == "currency" && property.Value.ValueKind == JsonValueKind.Null;
                    if (!nullHoldCurrency)
                    {
                        Assert.DoesNotContain(property.Name, forbiddenProperties);
                    }

                    AssertNoMoney(property.Value, forbiddenProperties, where, property.Name == "advanceHold");
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    AssertNoMoney(item, forbiddenProperties, where, insideHold);
                }

                break;
            case JsonValueKind.Number:
                Assert.True(!SeedAmounts.Contains(element.GetDecimal()), $"{where} trae el monto {element.GetRawText()}.");
                break;
        }
    }
}
