using System.Globalization;
using Modules.Pos.Domain.Restaurant;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Con qué se audita un plato: su cuenta, su producto y su cantidad.</summary>
internal static class CheckItemAudit
{
    public static IReadOnlyCollection<string> FieldsOf(TableCheck check, CheckItem item) =>
    [
        $"check:{check.Id.Value}",
        string.Create(CultureInfo.InvariantCulture, $"item:{item.ProductCode}:{item.Quantity:0.##}"),
    ];
}
