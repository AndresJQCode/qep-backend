namespace Modules.Quotations.Application;

public static class QuotationsPermissions
{
    public const string QuotationRead = "quotations.quotation.read";
    public const string QuotationManage = "quotations.quotation.manage";

    /// <summary>
    /// Spec 2026-12-15 (proyectos, rebanada 2): leer y gestionar las cotizaciones de proyecto. Los literales se repiten porque
    /// Quotations no referencia Projects; la constante, la definición y la política son las de <c>ProjectsPermissions</c> y las
    /// amarra <c>ProjectsPermissionsParityTests</c>. Sin la política el síntoma sería 500, no 403.
    /// </summary>
    public const string ProjectRead = "projects.read";

    /// <inheritdoc cref="ProjectRead"/>
    public const string ProjectManage = "projects.manage";
}
