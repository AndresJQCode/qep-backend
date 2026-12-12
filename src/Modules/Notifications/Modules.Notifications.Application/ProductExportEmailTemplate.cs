namespace Modules.Notifications.Application;

/// <summary>
/// Renderiza el email con el enlace de descarga de una exportación del catálogo. Gemelo de
/// <see cref="CustomerExportEmailTemplate"/>: plantilla inmutable, variables en allowlist
/// (destinatario, enlace, nombre de archivo, cantidad y vencimiento) y localización en español.
///
/// El vencimiento se dice explícitamente porque el enlace caduca: sin esa frase, un enlace que deja
/// de funcionar se lee como una falla del sistema en vez de como lo que es.
/// </summary>
public static class ProductExportEmailTemplate
{
    public const string TemplateRef = "catalog.product-export-ready.v1";

    private static readonly ExportReadyEmailText Text = new(
        "Tu exportación de productos está lista",
        "La exportación que solicitaste ya está lista:",
        "1 producto",
        "productos");

    public static EmailMessage Render(
        string recipientAddress,
        string downloadUrl,
        string fileName,
        int productCount,
        DateTimeOffset expiresAt,
        EmailRegionalFormat format) =>
        ExportReadyEmail.Render(recipientAddress, Text, downloadUrl, fileName, productCount, expiresAt, format);
}
