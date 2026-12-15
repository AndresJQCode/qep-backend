using System.Text.Json;
using BuildingBlocks.Application;
using Modules.Audit.Domain;
using Modules.Siigo.Domain;

namespace Modules.Siigo.Application.Settings;

/// <summary>
/// Spec 2026-12-15 §2: el espejo del vínculo empresa-conexión en <c>siigo.settings.company_id</c>, que la emisión de facturas todavía lee
/// hasta que se retire (fuera de este spec). Facturación electrónica es la fuente; esto sólo refleja lo que ella escribe, dentro de su
/// transacción (el adaptador <c>SiigoInvoicingProvider</c> enrola el <c>SiigoDbContext</c> en ella). Primero suelta, después asigna: el
/// índice <c>IX_settings_tenant_company</c> no ve nunca a dos conexiones con la misma empresa. Audita <c>siigo.settings.updated</c> con el
/// nombre del paso (<c>company</c>), como el paso «Empresa» del asistente.
/// </summary>
public sealed class SiigoCompanyMirror(
    ISiigoSettingsRepository settingsRepository,
    ISiigoUnitOfWork unitOfWork,
    ISiigoAuditRecorder auditRecorder,
    IClock clock)
{
    public async Task ApplyAsync(
        Guid tenantId,
        Guid companyId,
        Guid actorId,
        Guid? releasedConnectionId,
        Guid? assignedConnectionId,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var released = false;
        if (releasedConnectionId is { } releasedId
            && await settingsRepository.FindAsync(tenantId, releasedId, withVariantLinks: false, cancellationToken) is { } previous
            && previous.CompanyId == companyId)
        {
            previous.ReleaseCompany();
            Audit(previous, actorId, now);
            released = true;
        }

        if (assignedConnectionId is not { } assignedId)
        {
            if (released)
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }

            return;
        }

        // Otra conexión (o una fila huérfana de una conexión borrada) que todavía lleva a la empresa la suelta: Invoicing ya decidió que
        // la empresa es de la conexión nueva.
        var holder = await settingsRepository.FindByCompanyAsync(tenantId, companyId, [], cancellationToken);
        if (holder is not null && holder.ConnectionId != assignedId)
        {
            holder.ReleaseCompany();
            Audit(holder, actorId, now);
            released = true;
        }

        if (released)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var settings = await settingsRepository.FindOrCreateAsync(tenantId, assignedId, withVariantLinks: false, cancellationToken)
            ?? throw new InvalidOperationException("The Siigo connection settings belong to another tenant.");
        if (settings.CompanyId != companyId)
        {
            settings.AssignCompany(companyId);
            Audit(settings, actorId, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    private void Audit(SiigoSettings settings, Guid actorId, DateTimeOffset now) =>
        auditRecorder.Record(
            settings.TenantId,
            actorId,
            AuditActorType.Human,
            SiigoAuditActions.SettingsUpdated,
            SiigoAuditActions.ConnectionResourceType,
            settings.ConnectionId.ToString(),
            JsonSerializer.Serialize(new[] { SiigoSettingsSteps.Company }),
            now);
}
