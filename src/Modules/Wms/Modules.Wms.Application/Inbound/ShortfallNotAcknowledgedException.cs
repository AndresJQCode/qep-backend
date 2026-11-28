using BuildingBlocks.Domain;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>
/// Cerrar con líneas cortas sin <c>acceptShortfall</c> (spec T3a §6.7): 422 <c>wms.inbound.shortfall_not_acknowledged</c> con las líneas en
/// el cuerpo del problema, para que la pantalla muestre qué faltó y le pida al supervisor la decisión. <c>ArrivedQty</c> es lo recibido más
/// lo dañado. Extiende <see cref="DomainException"/> y no <c>WmsDomainException</c>, que es sellada: el mapeo central da el mismo 422.
/// </summary>
public sealed class ShortfallNotAcknowledgedException(IReadOnlyList<InboundShortfall> lines)
    : DomainException(
        WmsErrorCodes.InboundShortfallNotAcknowledged,
        "Faltan unidades en este documento: confirma que quieres cerrarlo con faltantes."),
      IHasProblemExtensions
{
    public IReadOnlyDictionary<string, object?> ProblemExtensions { get; } = new Dictionary<string, object?>
    {
        ["lines"] = lines
            .Select(line => new
            {
                sourceLineId = line.SourceLineId,
                code = line.Code,
                expectedQty = line.ExpectedQty,
                arrivedQty = line.ArrivedQty,
                shortfallQty = line.ShortfallQty,
            })
            .ToList(),
    };
}
