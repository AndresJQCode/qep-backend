namespace Modules.Projects.Infrastructure;

/// <summary>Spec 2026-12-20 (rebanada 8): los jobs de Proyectos, con defaults en código. <c>Projects:Workers:Enabled</c> (verdadero por defecto)
/// los apaga: las pruebas que llaman <c>RunOnceAsync</c> a mano lo usan.</summary>
public sealed class ProjectsWorkerOptions
{
    public const string SectionName = "Projects:Workers";

    /// <summary>Cada cuánto busca cronómetros que llegaron a 8 horas corriendo. El aviso llega a más tardar este tiempo después.</summary>
    public int RunningLongTimerIntervalMinutes { get; set; } = 5;

    /// <summary>Spec 2026-12-22 (tarjeta 640): cada cuánto busca hitos por fecha que ya llegaron a su día. El hito queda cobrable a más tardar este
    /// tiempo después de la medianoche de la empresa.</summary>
    public int MilestoneDueIntervalMinutes { get; set; } = 15;

    /// <summary>Spec 2026-12-23 (tarjeta 653): cada cuánto busca cortes mensuales que ya terminaron. El borrador nace a más tardar este tiempo
    /// después de la medianoche de la empresa.</summary>
    public int BillingCutIntervalMinutes { get; set; } = 15;

    /// <summary>Tarjeta 806: cada cuánto busca cierres cuyo plazo de soporte está por vencer. El aviso sale a más tardar este tiempo después de la
    /// medianoche de la empresa del día en que faltan siete.</summary>
    public int SupportEndingIntervalMinutes { get; set; } = 15;
}
