namespace Modules.Invoicing.Domain;

/// <summary>El estado <b>efectivo</b> de un pedido de una tanda (spec 2026-11-24 §2): lo que se devuelve al leer. El guardado es lo que
/// pasó en la tanda; un pedido que quedó por confirmar sigue a su factura, que otra tanda puede reenviar o una persona resolver.
/// <see cref="CanResend"/>, <see cref="CanResolve"/> y <see cref="MissingAvailableAt"/> sólo vienen con valor en uno por confirmar.</summary>
public sealed record InvoiceBatchItemState(
    InvoiceBatchItemStatus Status,
    string? ErrorCode,
    string? InvoiceNumber,
    bool CanResend,
    bool CanResolve,
    DateTimeOffset? MissingAvailableAt)
{
    /// <summary>El orden fijo en que se cuentan los estados: viajan todos, incluso en cero.</summary>
    public static IReadOnlyList<InvoiceBatchItemStatus> CountOrder { get; } =
    [
        InvoiceBatchItemStatus.Pending,
        InvoiceBatchItemStatus.Sending,
        InvoiceBatchItemStatus.Invoiced,
        InvoiceBatchItemStatus.ToConfirm,
        InvoiceBatchItemStatus.Failed,
        InvoiceBatchItemStatus.Skipped,
    ];
}
