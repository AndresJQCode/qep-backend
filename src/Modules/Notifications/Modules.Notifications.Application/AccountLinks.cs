namespace Modules.Notifications.Application;

/// <summary>
/// Los enlaces de los correos de cuenta, armados contra <c>Notifications:AppBaseUrl</c> (la base del
/// frontend) y no contra <c>InvitationUrl</c>. El token va escapado: es base64url, pero el enlace no
/// debe depender de eso.
/// </summary>
public static class AccountLinks
{
    public static string VerifyEmail(string appBaseUrl, string token) =>
        $"{Trim(appBaseUrl)}/verify-email?token={Uri.EscapeDataString(token)}";

    public static string ResetPassword(string appBaseUrl, string token) =>
        $"{Trim(appBaseUrl)}/reset-password?token={Uri.EscapeDataString(token)}";

    public static string Login(string appBaseUrl) => $"{Trim(appBaseUrl)}/login";

    public static string ForgotPassword(string appBaseUrl) => $"{Trim(appBaseUrl)}/forgot-password";

    /// <summary>
    /// El link de la invitación de un mayorista (ruling W1): la pantalla <c>/wholesale-invitations/{token}</c> del frontend, sin
    /// una variable propia que el pipeline tenga que dar de alta. <paramref name="emailProof"/> va como <c>?ev=</c> sólo en el link
    /// del correo (spec 2026-11-24): le deja saber al backend que quien llega controla ese buzón. El link para «Copiar» y el de
    /// WhatsApp no la llevan.
    /// </summary>
    public static string WholesaleInvitation(string appBaseUrl, string token, string? emailProof = null)
    {
        var link = $"{Trim(appBaseUrl)}/wholesale-invitations/{Uri.EscapeDataString(token)}";
        return string.IsNullOrEmpty(emailProof) ? link : $"{link}?ev={Uri.EscapeDataString(emailProof)}";
    }

    /// <summary>
    /// La página sin sesión de la SPA donde el cliente lee y aprueba una cotización de proyecto (spec 2026-12-15 de envío):
    /// <c>{App}/cotizacion/{slug}#token=…</c>. El slug y el token van escapados. El token es secreto: este enlace sólo va en el correo y
    /// lo lleva en el fragmento, que el navegador nunca manda al servidor (ni en la petición ni en <c>Referer</c>), así que no queda en el
    /// log de acceso de la SPA, de la CDN ni de un proxy. La SPA lo lee de <c>location.hash</c>.
    /// </summary>
    public static string ProjectQuotationApproval(string appBaseUrl, string tenantSlug, string token) =>
        PublicPage(appBaseUrl, "cotizacion", tenantSlug, token);

    /// <summary>La página sin sesión de la SPA donde el cliente responde una prefactura (spec 2026-12-23, tarjeta 659):
    /// <c>{App}/prefactura/{slug}#token=…</c>, con las mismas reglas que <see cref="ProjectQuotationApproval"/>.</summary>
    public static string ProjectPreInvoice(string appBaseUrl, string tenantSlug, string token) =>
        PublicPage(appBaseUrl, "prefactura", tenantSlug, token);

    /// <summary>The detail of a support ticket or task in the SPA, for the email of an escalated assignment.</summary>
    public static string SupportTask(string appBaseUrl, Guid ticketId) => $"{Trim(appBaseUrl)}/support/{ticketId:D}";

    /// <summary>The profile of an HR employee in the SPA, for the links of the birthday digest email.</summary>
    public static string HrEmployee(string appBaseUrl, Guid employeeId) => $"{Trim(appBaseUrl)}/hr/employees/{employeeId:D}";

    /// <summary>The detail of a leave request in the SPA, for the email that tells an approver a new one arrived.</summary>
    public static string PayrollLeaveRequest(string appBaseUrl, Guid requestId) => $"{Trim(appBaseUrl)}/hr/requests/{requestId:D}";

    /// <summary>The «Mis solicitudes» screen of the SPA, for the email that tells an employee how their request was answered.</summary>
    public static string PayrollMyRequests(string appBaseUrl) => $"{Trim(appBaseUrl)}/payroll/my-requests";

    /// <summary>
    /// La pantalla de la SPA que pide <c>download-url</c> con la sesión de quien abre el enlace, para el correo y la campana de una
    /// exportación a Excel lista. El enlace no descarga nada por sí mismo: exige sesión y el permiso de Storage del módulo dueño.
    /// </summary>
    public static string ExportDownload(string appBaseUrl, Guid tenantId, Guid fileId) =>
        $"{Trim(appBaseUrl)}/exports/{fileId:D}?tenantId={tenantId:D}";

    private static string PublicPage(string appBaseUrl, string page, string tenantSlug, string token) =>
        $"{Trim(appBaseUrl)}/{page}/{Uri.EscapeDataString(tenantSlug)}#token={Uri.EscapeDataString(token)}";

    private static string Trim(string appBaseUrl) => appBaseUrl.TrimEnd('/');
}
