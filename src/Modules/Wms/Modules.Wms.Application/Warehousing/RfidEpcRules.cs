using FluentValidation;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

/// <summary>Las reglas del lote de EPC que comparten las etiquetas RFID y el conteo de una estantería. El formato lo decide
/// <see cref="RfidEpc"/>. La cantidad se mide sobre la lista recibida, antes de quitar repetidos.</summary>
public static class RfidEpcRules
{
    /// <summary>El tope de consultar y asociar.</summary>
    public const int MaxPerRequest = 500;

    /// <summary>El tope de un conteo: una estantería entera.</summary>
    public const int MaxPerCount = 2000;

    public static bool HasValidCount(IReadOnlyList<string>? epcs, int min = 1, int max = MaxPerRequest) =>
        epcs is not null && epcs.Count >= min && epcs.Count <= max;

    public static void EpcCount<T>(
        this IRuleBuilder<T, IReadOnlyList<string>?> rule, int min = 1, int max = MaxPerRequest) =>
        rule.Must(epcs => HasValidCount(epcs, min, max)).WithMessage($"Between {min} and {max} EPCs are required.");

    public static IRuleBuilderOptions<T, string> EpcFormat<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(RfidEpc.IsValid).WithMessage(RfidEpc.FormatMessage);
}
