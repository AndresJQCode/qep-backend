using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Los motivos del ajuste de «Editar pedido» (tarjeta 941). Lo comparten el guardado y el cálculo previo, en dos pasos:
/// <see cref="PrepareAsync"/> antes de tocar las líneas y <see cref="Apply"/> después, porque un motivo se decide contra cómo
/// quedaron.
/// </summary>
internal static class WholesaleReasonEdits
{
    /// <summary>
    /// Rechaza el bloque en un pedido que no es mayorista, antes de tocar nada, y captura lo pedido en uno por aprobar que no
    /// lo tiene (creado antes de guardarlo, o por un pod viejo), sólo si nadie le ha cambiado las líneas: su historial no tiene
    /// un <c>ItemsChanged</c>. Ya editado, lo pedido no se conoce y el pedido sigue sin ajustes ni motivos. Va antes de tocar
    /// las líneas.
    /// </summary>
    public static async Task PrepareAsync(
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

        // La lectura del historial sólo ocurre en un pedido sin captura.
        if (!order.IsAwaitingWholesaleApproval || order.RequestedLines.Count > 0)
        {
            return;
        }

        var history = await orders.ListHistoryAsync(tenantId, order.Id, cancellationToken);
        if (history.All(entry => entry.EventType != OrderHistoryEventType.ItemsChanged))
        {
            order.CaptureRequestedLines();
        }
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
