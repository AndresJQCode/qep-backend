using FluentValidation;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Las reglas del lote de EPC que comparten consultar y asociar. El formato lo decide <see cref="RfidEpc"/>.</summary>
public static class RfidEpcRules
{
    /// <summary>Se mide sobre la lista recibida, antes de quitar repetidos.</summary>
    public const int MaxPerRequest = 500;

    public static bool HasValidCount(IReadOnlyList<string> epcs) => epcs is { Count: >= 1 and <= MaxPerRequest };

    public static void EpcCount<T>(this IRuleBuilder<T, IReadOnlyList<string>> rule) =>
        rule.Must(HasValidCount).WithMessage($"Between 1 and {MaxPerRequest} EPCs are required.");

    public static IRuleBuilderOptions<T, string> EpcFormat<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(RfidEpc.IsValid).WithMessage("The EPC must be 4 to 124 hexadecimal characters, in groups of 4.");
}
