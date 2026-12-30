using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Los motivos del ajuste de «Editar pedido» (tarjeta 941). Lo comparten el guardado y el cálculo previo, en dos pasos:
/// <see cref="PrepareAsync"/> antes de tocar las líneas y <see cref="Apply"/> después, porque un motivo se decide contra cómo
/// quedaron.
/// </summary>
internal static class WholesaleReasonEdits
{
    /// <summary>Rechaza el bloque en un pedido que no es mayorista, antes de tocar nada.</summary>
    public static Task PrepareAsync(
        Order order,
        IReadOnlyList<WholesaleReasonRequest>? reasons,
        IOrderRepository orders,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (reasons is not null)
        {
            order.EnsureAcceptsChangeReasons();
        }

        return Task.CompletedTask;
    }

    /// <summary>Limpia los motivos de las líneas que volvieron a lo pedido y, si el cuerpo trae la lista, la aplica. Devuelve
    /// los motivos que cambiaron por la lista, para el historial.</summary>
    public static IReadOnlyList<OrderChangeReasonEdit> Apply(
        Order order,
        IReadOnlyList<WholesaleReasonRequest>? reasons,
        MemberId updatedBy,
        DateTimeOffset now)
    {
        order.DropSettledChangeReasons();
        return reasons is null
            ? []
            : order.SetChangeReasons(reasons.ToDictionary(entry => entry.VariantId, entry => entry.Reason), updatedBy, now);
    }
}
