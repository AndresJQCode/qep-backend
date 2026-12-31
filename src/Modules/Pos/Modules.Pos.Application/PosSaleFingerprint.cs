using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.Application;

/// <summary>
/// Huella del request (spec, «Crear venta — idempotencia»): SHA-256 en hex minúscula de un JSON
/// canónico con posiciones fijas, [cashSessionId, [[variantId, quantity, discountPercentage,
/// expectedUnitPrice, expectedTaxPercentage], …], [[method, amount, tendered, reference], …]]. Los
/// decimales van como texto 0.## (la escala ya está validada: 2, 2.0 y 2.00 son lo mismo) y lo
/// ausente como null de JSON, así null no se confunde con "" y un separador dentro de una cadena no
/// imita otro reparto de campos. Se eligió la huella y no "total + líneas" porque dos carritos
/// distintos pueden dar el mismo total. Desde las variantes (spec 2026-10-20 §5) la línea se
/// identifica por su variante: el mismo id de venta con otra talla del mismo producto es otro
/// carrito, no una repetición. Con cliente identificado (spec 2026-10-14, decisión 6) se agrega un
/// cuarto elemento, el customerId en "D", y SÓLO cuando viene: sin cliente el arreglo sigue siendo de
/// tres elementos y la huella es byte a byte la de antes, así un reintento en vuelo durante el
/// despliegue (cuerpo viejo, sin customerId) no falla con pos.sale.id_conflict. Con cliente, otro
/// cliente es otro carrito.
/// </summary>
internal static class PosSaleFingerprint
{
    public static string Compute(CreatePosSaleCommand command)
    {
        List<object?> canonical =
        [
            command.CashSessionId.ToString("D"),
            command.Lines
                .Select(line => new object?[]
                {
                    line.VariantId.ToString("D"),
                    Format(line.Quantity),
                    Format(line.DiscountPercentage),
                    Format(line.ExpectedUnitPrice),
                    line.ExpectedTaxPercentage.ToString(CultureInfo.InvariantCulture),
                })
                .ToArray(),
            Payments(command.Payments),
        ];

        return Hash(canonical, command.CustomerId);
    }

    /// <summary>
    /// La huella de cobrar una mesa (spec 911): ["table-check", checkId, cashSessionId, expectedTotal, tipAmount, pagos], más el
    /// cliente sólo si viene. Con <c>items</c> (spec 913) lleva, después de los pagos y antes del cliente, [[itemId, quantity], …] en
    /// el orden del cuerpo; sin ellos es byte a byte la de la 911, así la repetición de un cobro guardado se sigue reconociendo. El
    /// primer elemento la separa de la de mostrador, cuyo primer elemento es un uuid. El total y la propina
    /// van con todos sus decimales: una propina inválida no puede pasar por repetición de una válida.
    /// </summary>
    public static string ComputeCharge(ChargeTableCheckCommand command)
    {
        List<object?> canonical =
        [
            "table-check",
            command.CheckId.ToString("D"),
            command.CashSessionId.ToString("D"),
            Exact(command.ExpectedTotal),
            Exact(command.TipAmount),
            Payments(command.Payments),
        ];

        if (command.Items is { } items)
        {
            canonical.Add(items.Select(item => new object?[] { item.ItemId.ToString("D"), Format(item.Quantity) }).ToArray());
        }

        return Hash(canonical, command.CustomerId);
    }

    private static object?[][] Payments(IReadOnlyList<PosPaymentRequest> payments) =>
        payments
            .Select(payment => new object?[]
            {
                payment.Method,
                Format(payment.Amount),
                Format(payment.Tendered),
                payment.Reference,
            })
            .ToArray();

    private static string Hash(List<object?> canonical, Guid? customerId)
    {
        if (customerId is { } id)
        {
            canonical.Add(id.ToString("D"));
        }

        var json = JsonSerializer.Serialize(canonical);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private static string? Exact(decimal? value) =>
        value?.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string? Format(decimal? value) =>
        value?.ToString("0.##", CultureInfo.InvariantCulture);
}
