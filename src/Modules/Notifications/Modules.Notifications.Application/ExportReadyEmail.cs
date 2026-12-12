using System.Net;

namespace Modules.Notifications.Application;

/// <summary>
/// Los textos que distinguen un correo de «exportación lista» de otro: el asunto, la frase de apertura y cómo se cuenta lo exportado
/// (singular con su número, y el plural que va después del conteo del tenant). Lo demás del correo es de <see cref="ExportReadyEmail"/>.
/// </summary>
public sealed record ExportReadyEmailText(string Subject, string Lead, string One, string Many);

/// <summary>
/// Renderiza el correo de una exportación a Excel lista (clientes, productos, proveedores y saldos de bodega). Cada plantilla
/// (<see cref="CustomerExportEmailTemplate"/> y sus gemelas) conserva su <c>TemplateRef</c> y su firma, y sólo aporta su
/// <see cref="ExportReadyEmailText"/>: un cambio en el cuerpo se hace una vez. Plantilla inmutable, variables en allowlist (destinatario,
/// enlace, nombre de archivo, cantidad y vencimiento) y localización en español.
///
/// El vencimiento se dice explícitamente porque la descarga caduca: sin esa frase, un enlace que deja de funcionar se lee como una falla
/// del sistema en vez de como lo que es.
/// </summary>
public static class ExportReadyEmail
{
    public static EmailMessage Render(
        string recipientAddress,
        ExportReadyEmailText text,
        string downloadUrl,
        string fileName,
        int count,
        DateTimeOffset expiresAt,
        EmailRegionalFormat format)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);

        // En la hora del tenant del export y sin etiqueta de huso (spec 2026-09-17, punto 8b): es la
        // hora que la persona ve en su reloj. El patrón de la fecha es el del tenant (spec 2026-10-23,
        // D-R2) y se escribe con InvariantCulture: la `/` es el separador de la cultura, no un literal.
        var expiry = format.Expiry(expiresAt);
        var counted = count == 1 ? text.One : $"{format.Count(count)} {text.Many}";

        // El cuerpo HTML lleva el enlace **escapado**; el de texto plano, crudo. No es simetría rota: un `&` sin declarar dentro de un
        // `href` deja el enlace a merced de cómo cada cliente de correo normalice el HTML (el enlace a la SPA lleva `?tenantId=`, y el
        // de un mensaje viejo es una URL prefirmada con parámetros `X-Amz-*` separados por `&`). En texto plano no hay entidades que
        // declarar: escaparlo ahí lo rompe.
        var htmlUrl = WebUtility.HtmlEncode(downloadUrl);
        var htmlFileName = WebUtility.HtmlEncode(fileName);

        var textBody =
            $"Hola,\n\n" +
            $"{text.Lead} {fileName} ({counted}).\n" +
            $"Descárgala desde este enlace:\n\n" +
            $"{downloadUrl}\n\n" +
            $"El enlace vence el {expiry}. Después de esa fecha tendrás que solicitar la " +
            $"exportación de nuevo.\n";

        var htmlBody =
            $"<p>Hola,</p>" +
            $"<p>{text.Lead} " +
            $"<strong>{htmlFileName}</strong> ({counted}).</p>" +
            $"<p><a href=\"{htmlUrl}\">Descargar exportación</a></p>" +
            $"<p>El enlace vence el {expiry}. Después de esa fecha tendrás que solicitar la " +
            $"exportación de nuevo.</p>";

        return new EmailMessage(recipientAddress, text.Subject, htmlBody, textBody);
    }
}
