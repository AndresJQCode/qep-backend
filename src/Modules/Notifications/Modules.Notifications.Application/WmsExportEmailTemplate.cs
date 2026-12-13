namespace Modules.Notifications.Application;

/// <summary>
/// Renderiza el correo con el enlace de descarga del Excel de saldos de bodega (spec WMS 2026-10-31, S15). Calcado de
/// <see cref="SupplierExportEmailTemplate"/> y con plantilla propia: reutilizar la de proveedores mandaría este correo con su asunto y
/// su texto.
///
/// El vencimiento se dice explícitamente porque el enlace caduca: sin esa frase, un enlace que deja de funcionar se lee como una
/// falla del sistema en vez de como lo que es.
/// </summary>
public static class WmsExportEmailTemplate
{
    public const string TemplateRef = "wms.export-ready.v1";

    private static readonly ExportReadyEmailText Text = new(
        "Tu exportación de saldos está lista",
        "La exportación de saldos que solicitaste ya está lista:",
        "1 fila",
        "filas");

    public static EmailMessage Render(
        string recipientAddress,
        string downloadUrl,
        string fileName,
        int rowCount,
        DateTimeOffset expiresAt,
        EmailRegionalFormat format) =>
        ExportReadyEmail.Render(recipientAddress, Text, downloadUrl, fileName, rowCount, expiresAt, format);
}
