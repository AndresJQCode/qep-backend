using System.Globalization;
using System.Net;
using System.Text;

namespace Modules.Notifications.Application;

/// <summary>Una línea del correo, con cada valor ya formateado: la plantilla imprime texto, no calcula.</summary>
public sealed record PurchaseOrderEmailLine(string Code, string Name, string Quantity, string UnitCost, string Subtotal);

/// <summary>Una retención del desglose del correo, ya formateada (spec 2026-12-17 rama 1, R7): nombre, tasa, base y monto.</summary>
public sealed record PurchaseOrderEmailWithholding(string Name, string Rate, string Base, string Amount);

/// <summary>
/// Lo que necesita el correo de una orden de compra al proveedor. Todo llega formateado con el formato regional del tenant (lo arma
/// Compras desde el mismo documento del PDF); Notifications no conoce el módulo de Compras. <paramref name="Notes"/> es null sin notas.
/// <paramref name="ShowsAmounts"/> en <c>false</c> (orden vinculada que todavía no tiene precio, decisión del owner 2026-11-19) omite
/// la tabla de montos: costo, subtotal y totales. El PDF adjunto sí lleva «—».
/// <para>Spec 2026-12-17 rama 1 (R7): <paramref name="Freight"/>, <paramref name="FreightTax"/>, <paramref name="VatSurplusNote"/>,
/// <paramref name="Withholdings"/>, <paramref name="RetentionTotal"/> y <paramref name="NetTotal"/> son nulos cuando la orden
/// no trae esos datos: el correo sale como hasta ahora.</para>
/// </summary>
public sealed record PurchaseOrderEmailInput(
    string ToAddress,
    string TenantName,
    string Number,
    string IssuedOn,
    string SupplierName,
    string Currency,
    string? Notes,
    IReadOnlyList<PurchaseOrderEmailLine> Lines,
    string Subtotal,
    string Tax,
    string Total,
    string FileName,
    ReadOnlyMemory<byte> Pdf,
    bool ShowsAmounts = true,
    bool PricesIncludeTax = false,
    string? Freight = null,
    string? FreightTax = null,
    string? VatSurplusNote = null,
    IReadOnlyList<PurchaseOrderEmailWithholding>? Withholdings = null,
    string? RetentionTotal = null,
    string? NetTotal = null);

/// <summary>
/// El correo que recibe el proveedor al enviarle una orden de compra: resumen en el cuerpo y el PDF adjunto. Tutea, como todo texto
/// del producto. El cuerpo HTML escapa todo lo que escribe una persona (nombre del proveedor, notas, nombres de producto).
/// </summary>
public static class PurchaseOrderEmailTemplate
{
    public const string TemplateRef = "purchases.order-sent.v1";

    public static EmailMessage Render(PurchaseOrderEmailInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var subject = $"Orden de compra {input.Number} de {input.TenantName}";

        var text = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"Hola {input.SupplierName},\n\n")
            .Append(CultureInfo.InvariantCulture, $"{input.TenantName} te envía la orden de compra {input.Number}, emitida el {input.IssuedOn}. ")
            .Append("Encuentras el detalle abajo y el PDF adjunto.\n\n");
        foreach (var line in input.Lines)
        {
            text.Append(CultureInfo.InvariantCulture, $"- {line.Code} · {line.Name}: {line.Quantity}");
            if (input.ShowsAmounts)
            {
                text.Append(CultureInfo.InvariantCulture, $" x {line.UnitCost} = {line.Subtotal}");
            }

            text.Append('\n');
        }

        if (input.ShowsAmounts)
        {
            text.Append(CultureInfo.InvariantCulture, $"\nSubtotal: {input.Subtotal}\nIVA: {input.Tax}\n");
            if (input.Freight is not null)
            {
                text.Append(CultureInfo.InvariantCulture, $"Envío: {input.Freight}\n");
            }

            if (input.FreightTax is not null)
            {
                text.Append(CultureInfo.InvariantCulture, $"IVA del envío: {input.FreightTax}\n");
            }

            text.Append(CultureInfo.InvariantCulture, $"Total ({input.Currency}): {input.Total}\n");
            if (input.VatSurplusNote is not null)
            {
                text.Append(CultureInfo.InvariantCulture, $"{input.VatSurplusNote}\n");
            }

            foreach (var withholding in input.Withholdings ?? [])
            {
                text.Append(CultureInfo.InvariantCulture, $"{withholding.Name} ({withholding.Rate} sobre {withholding.Base}): -{withholding.Amount}\n");
            }

            if (input.RetentionTotal is not null)
            {
                text.Append(CultureInfo.InvariantCulture, $"Total retenciones: {input.RetentionTotal}\n");
            }

            if (input.NetTotal is not null)
            {
                text.Append(CultureInfo.InvariantCulture, $"Neto a pagar: {input.NetTotal}\n");
            }
        }

        if (!string.IsNullOrWhiteSpace(input.Notes))
        {
            text.Append(CultureInfo.InvariantCulture, $"\nNotas: {input.Notes}\n");
        }

        var html = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<p>Hola {Html(input.SupplierName)},</p>")
            .Append(CultureInfo.InvariantCulture, $"<p>{Html(input.TenantName)} te envía la orden de compra <strong>{Html(input.Number)}</strong>, ")
            .Append(CultureInfo.InvariantCulture, $"emitida el {Html(input.IssuedOn)}. Encuentras el detalle abajo y el PDF adjunto.</p>")
            .Append("<table cellpadding=\"6\" cellspacing=\"0\" border=\"1\" style=\"border-collapse:collapse\">")
            // Una orden vinculada al mayorista trae el unitario con IVA y el total de la línea, como su PDF (spec 2026-12-17).
            .Append(input.ShowsAmounts && input.PricesIncludeTax
                ? "<tr><th>Código</th><th>Producto</th><th>Cantidad</th><th>Vr. unitario</th><th>Vr. total</th></tr>"
                : input.ShowsAmounts
                ? "<tr><th>Código</th><th>Producto</th><th>Cantidad</th><th>Costo</th><th>Subtotal</th></tr>"
                : "<tr><th>Código</th><th>Producto</th><th>Cantidad</th></tr>");
        foreach (var line in input.Lines)
        {
            html.Append(CultureInfo.InvariantCulture, $"<tr><td>{Html(line.Code)}</td><td>{Html(line.Name)}</td>")
                .Append(CultureInfo.InvariantCulture, $"<td>{Html(line.Quantity)}</td>");
            if (input.ShowsAmounts)
            {
                html.Append(CultureInfo.InvariantCulture, $"<td>{Html(line.UnitCost)}</td><td>{Html(line.Subtotal)}</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</table>");
        if (input.ShowsAmounts)
        {
            html.Append(CultureInfo.InvariantCulture, $"<p>Subtotal: {Html(input.Subtotal)}<br>IVA: {Html(input.Tax)}<br>");
            if (input.Freight is not null)
            {
                html.Append(CultureInfo.InvariantCulture, $"Envío: {Html(input.Freight)}<br>");
            }

            if (input.FreightTax is not null)
            {
                html.Append(CultureInfo.InvariantCulture, $"IVA del envío: {Html(input.FreightTax)}<br>");
            }

            html.Append(CultureInfo.InvariantCulture, $"Total ({Html(input.Currency)}): <strong>{Html(input.Total)}</strong></p>");
            if (input.VatSurplusNote is not null)
            {
                html.Append(CultureInfo.InvariantCulture, $"<p>{Html(input.VatSurplusNote)}</p>");
            }

            if (input.Withholdings is { Count: > 0 })
            {
                html.Append("<p>Retenciones:<br>");
                foreach (var withholding in input.Withholdings)
                {
                    html.Append(CultureInfo.InvariantCulture, $"{Html(withholding.Name)} ({Html(withholding.Rate)} sobre {Html(withholding.Base)}): -{Html(withholding.Amount)}<br>");
                }

                if (input.RetentionTotal is not null)
                {
                    html.Append(CultureInfo.InvariantCulture, $"Total retenciones: {Html(input.RetentionTotal)}");
                }

                html.Append("</p>");
            }

            if (input.NetTotal is not null)
            {
                html.Append(CultureInfo.InvariantCulture, $"<p>Neto a pagar: <strong>{Html(input.NetTotal)}</strong></p>");
            }
        }

        if (!string.IsNullOrWhiteSpace(input.Notes))
        {
            html.Append(CultureInfo.InvariantCulture, $"<p>Notas: {Html(input.Notes)}</p>");
        }

        return new EmailMessage(
            input.ToAddress,
            subject,
            html.ToString(),
            text.ToString(),
            [new EmailAttachment(input.FileName, "application/pdf", input.Pdf)]);
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);
}
