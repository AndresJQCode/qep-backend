using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// Una orden de compra del cliente como la pestaña Cobros la dibuja (tarjeta 664). <c>Amount</c>, <c>Invoiced</c> y <c>Balance</c> son <b>antes
/// de IVA</b>. <c>Invoiced</c> suma la base (ya sin el anticipo) de los cobros facturados o pagados con esta orden y en su moneda;
/// <c>Balance</c> es <c>Amount − Invoiced</c>, <c>null</c> sin valor, y puede ser negativo: avisa y no frena. Se calculan al leer y aquí, para que
/// la pantalla no sume nada. <c>MilestoneIds</c> y <c>ChargeIds</c> viajan completas, también vacías; en una anulada son lo que cubría.
/// </summary>
public sealed record ClientPurchaseOrderDto(
    Guid Id,
    string Number,
    DateOnly IssuedOn,
    decimal? Amount,
    string Currency,
    IReadOnlyList<Guid> MilestoneIds,
    IReadOnlyList<Guid> ChargeIds,
    decimal Invoiced,
    decimal? Balance,
    string? Note,
    string FileName,
    string? VoidReason,
    DateTimeOffset? VoidedAt,
    DateTimeOffset CreatedAt)
{
    /// <summary>El único sitio de <c>invoiced</c> y <c>balance</c>. <paramref name="charges"/> son los cobros del proyecto.</summary>
    public static ClientPurchaseOrderDto Of(ClientPurchaseOrder order, IReadOnlyList<ProjectCharge> charges)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(charges);
        var invoiced = charges
            .Where(charge => charge.PurchaseOrderId == order.Id
                && charge.Status is ProjectChargeStatus.Invoiced or ProjectChargeStatus.Paid
                && string.Equals(charge.Currency, order.Currency, StringComparison.Ordinal))
            .Sum(charge => charge.Base);
        IReadOnlyList<Guid> chargeIds = order.IsInForce
            ? [.. charges
                .Where(charge => charge.PurchaseOrderId == order.Id && charge.Status != ProjectChargeStatus.Voided)
                .Select(charge => charge.Id)]
            : order.VoidedChargeIds;
        return new ClientPurchaseOrderDto(
            order.Id,
            order.Number,
            order.IssuedOn,
            order.Amount,
            order.Currency,
            order.MilestoneIds,
            chargeIds,
            invoiced,
            order.Amount - invoiced,
            order.Note,
            order.FileName,
            order.VoidReason,
            order.VoidedAt,
            order.CreatedAt);
    }
}

/// <summary>La sesión de subida del archivo: el navegador hace el <c>PUT</c> a <c>UploadUrl</c> con exactamente <c>Headers</c>.</summary>
public sealed record ClientPurchaseOrderUploadSessionDto(Guid FileId, string UploadUrl, IReadOnlyDictionary<string, string> Headers);

/// <summary>La URL firmada, de 5 minutos, del archivo de la orden.</summary>
public sealed record ClientPurchaseOrderDownloadDto(string Url);
