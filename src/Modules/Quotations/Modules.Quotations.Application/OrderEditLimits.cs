using FluentValidation;
using FluentValidation.Results;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

/// <summary>Los topes de «Editar pedido» (tarjeta 947). Son relativos a lo guardado porque un pedido puede nacer más grande
/// por otra ruta (crear, convertir, sumar líneas, Shopify) y no puede quedar sin editar: por eso no viven en el validador,
/// que no conoce el pedido.</summary>
internal static class OrderEditLimits
{
    public const int MaxListEntries = 500;

    public const int NotesMaxLength = 4000;

    /// <summary>La nota admite <see cref="NotesMaxLength"/> caracteres, medidos recortados, o el largo de la guardada si es
    /// mayor: toda nota guardada se puede reenviar y acortar, pero no crecer. Se compara el largo y no el texto porque un
    /// <c>textarea</c> convierte <c>\r\n</c> en <c>\n</c>.</summary>
    public static void EnsureNotesLength(Order order, string? notes)
    {
        var limit = Math.Max(NotesMaxLength, order.Notes?.Length ?? 0);
        if ((notes?.Trim().Length ?? 0) > limit)
        {
            throw new ValidationException(
                [new ValidationFailure(nameof(IOrderEdits.Notes), $"La nota admite hasta {limit} caracteres.")]);
        }
    }

    /// <summary>Cada lista admite <see cref="MaxListEntries"/> elementos, o los que el pedido ya tiene si son más. Va antes
    /// del validador, para que una lista enorme dé un solo error. El pedido se lee sólo si alguna pasa.</summary>
    public static async Task EnsureListSizesAsync(
        IOrderEdits edits, IOrderRepository orders, Guid tenantId, Guid orderId, CancellationToken cancellationToken)
    {
        var items = edits.Items.Count;
        var gifts = edits.Gifts?.Count ?? 0;
        var reasons = edits.WholesaleReasons?.Count ?? 0;
        if (items <= MaxListEntries && gifts <= MaxListEntries && reasons <= MaxListEntries)
        {
            return;
        }

        var order = await orders.FindUntrackedByIdAsync(tenantId, new OrderId(orderId), cancellationToken)
            ?? throw OrderNotFound.ById(orderId);
        var failures = new List<ValidationFailure>();
        Check(nameof(IOrderEdits.Items), items, order.Items.Count(item => !item.IsGift), "productos");
        Check(nameof(IOrderEdits.Gifts), gifts, order.Items.Count(item => item.IsGift), "regalos");
        Check(nameof(IOrderEdits.WholesaleReasons), reasons, order.RequestedLines.Count, "motivos");
        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }

        void Check(string property, int sent, int stored, string noun)
        {
            var limit = Math.Max(MaxListEntries, stored);
            if (sent > limit)
            {
                failures.Add(new ValidationFailure(property, $"El pedido admite hasta {limit} {noun}."));
            }
        }
    }
}
