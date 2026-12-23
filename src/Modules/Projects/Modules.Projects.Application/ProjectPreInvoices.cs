using Modules.Projects.Domain;

namespace Modules.Projects.Application;

/// <summary>
/// El único sitio que lee la opción de prefactura y la cuenta, pide el número y genera (spec 2026-12-23, tarjeta 658). Lo usan los caminos que
/// dejan un cobro listo (marcar un hito o el soporte, el proceso por fecha y confirmar un borrador de horas) y el <c>POST …/pre-invoice</c>.
/// <b>Todo va con la transacción del cobro ya abierta</b>: el número es el consecutivo de la empresa en su propia serie y, si algo falla, vuelve.
/// Quien además toma el contador de cobros lo toma <b>primero</b>.
/// </summary>
public sealed class ProjectPreInvoiceGenerator(
    IProjectBillingSettingsRepository settings, IProjectPreInvoiceNumberGenerator numbers)
{
    /// <summary>La opción viva: apagada en un proyecto sin ajustes.</summary>
    internal async Task<bool> IsRequiredAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken) =>
        (await settings.FindAsync(tenantId, projectId, cancellationToken))?.PreInvoiceEnabled ?? false;

    /// <summary>La prefactura de un cobro que acaba de quedar listo. Con la opción apagada no pide número y devuelve <c>null</c>.</summary>
    internal async Task<ProjectPreInvoice?> GenerateIfRequiredAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(charge);
        var stored = await settings.FindAsync(tenantId, charge.ProjectId, cancellationToken);
        return stored is { PreInvoiceEnabled: true }
            ? await GenerateAsync(tenantId, quoted, issuer, stored, charge, now, cancellationToken)
            : null;
    }

    private async Task<ProjectPreInvoice> GenerateAsync(
        Guid tenantId,
        bool quoted,
        ProjectsBillingIssuer? issuer,
        ProjectBillingSettings? stored,
        ProjectCharge charge,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var number = await numbers.NextAsync(tenantId, cancellationToken);
        return charge.GeneratePreInvoice(
            number, ProjectBillingIssuerFacts.PayeeOf(quoted, issuer, stored), stored?.PreInvoiceEnabled ?? false, now);
    }
}
