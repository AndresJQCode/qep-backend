namespace Modules.Notifications.Application;

/// <summary>
/// Renderiza el email con el enlace de descarga de una exportación de clientes. Mismo criterio que
/// <see cref="InvitationEmailTemplate"/>: plantilla inmutable, variables en allowlist (destinatario,
/// enlace, nombre de archivo, cantidad y vencimiento) y localización en español para la v1.
///
/// El vencimiento se dice explícitamente porque el enlace caduca: sin esa frase, un enlace que deja
/// de funcionar se lee como una falla del sistema en vez de como lo que es.
/// </summary>
public static class CustomerExportEmailTemplate
{
    public const string TemplateRef = "customers.export-ready.v1";

    private static readonly ExportReadyEmailText Text = new(
        "Tu exportación de clientes está lista",
        "La exportación que solicitaste ya está lista:",
        "1 cliente",
        "clientes");

    public static EmailMessage Render(
        string recipientAddress,
        string downloadUrl,
        string fileName,
        int customerCount,
        DateTimeOffset expiresAt,
        EmailRegionalFormat format) =>
        ExportReadyEmail.Render(recipientAddress, Text, downloadUrl, fileName, customerCount, expiresAt, format);
}
