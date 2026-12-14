namespace Modules.Payroll.Application;

// Tres segmentos, module.resource.action, como los demás permisos. Los cuatro del spec 2026-11-21: todos ven plata, así que
// ninguno entra en un rol que no sea admin de fábrica. Cada escritura exige también `PeriodRead` (D-1), salvo la configuración.
public static class PayrollPermissions
{
    public const string PeriodRead = "payroll.period.read";

    public const string PeriodManage = "payroll.period.manage";

    public const string PeriodApprove = "payroll.period.approve";

    public const string SettingsManage = "payroll.settings.manage";

    /// <summary>Lo lleva el rol «Empleado» (spec 2026-12-13): sólo ve lo suyo, por eso no sigue la regla «sólo admin» de los otros
    /// cuatro.</summary>
    public const string RequestOwn = "payroll.request.own";

    /// <summary>RRHH carga los saldos de vacaciones y, desde la rebanada 4, responde solicitudes (spec 2026-12-13): de fábrica
    /// sólo <c>admin</c>.</summary>
    public const string RequestManage = "payroll.request.manage";
}
