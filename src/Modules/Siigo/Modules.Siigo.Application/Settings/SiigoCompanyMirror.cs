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
/// nombre del paso (<c>company</c>), como el paso «Empresa» del asistente. Borrar una conexión no limpia su configuración (<c>siigo.settings</c>
/// no tiene FK a Integrations): la fila huérfana que todavía lleva a la empresa se borra, como lo hacía la ruta vieja, y una conexión viva
/// sólo suelta la empresa.
/// </summary>
public sealed class SiigoCompanyMirror(
    ISiigoSettingsRepository settingsRepository,
    ISiigoConnectionDirectory connections,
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
        long? expectedConnectionVersion,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var released = false;
        if (releasedConnectionId is { } releasedId
            && await settingsRepository.FindAsync(tenantId, releasedId, withVariantLinks: false, cancellationToken) is { } previous)
        {
            // La versión esperada es de la conexión que quien llama nombró: la asignada y, si el cambio sólo suelta, la soltada. La
            // primera escritura de esta operación sobre la conexión (aquí, al soltarla de su empresa anterior) sube su versión, así que
            // es la que la compara; la que la asigna después ya no la recibe.
            if (assignedConnectionId is null && expectedConnectionVersion is { } expectedRelease)
            {
                SiigoSettingsSupport.EnsureVersion(previous, expectedRelease);
            }

            if (previous.CompanyId == companyId)
            {
                await ReleaseAsync(previous, actorId, now, cancellationToken);
                released = true;
            }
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
        // La conexión que Invoicing acaba de soltar ya quedó sin empresa en memoria: la consulta la sigue viendo porque el guardado es
        // después, y soltarla otra vez subiría su versión y su auditoría por segunda vez.
        if (holder is not null && holder.ConnectionId != assignedId && holder.CompanyId == companyId)
        {
            await ReleaseAsync(holder, actorId, now, cancellationToken);
            released = true;
        }

        if (released)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var settings = await settingsRepository.FindOrCreateAsync(tenantId, assignedId, withVariantLinks: false, cancellationToken)
            ?? throw new InvalidOperationException("The Siigo connection settings belong to another tenant.");
        // Tarjeta 516: el If-Match de la ruta vieja llega hasta aquí. Se compara contra lo que se acaba de releer, dentro de la
        // transacción, antes de modificar: si la configuración cambió desde que el handler la leyó, 412 y se deshace todo (la
        // asignación, su auditoría y lo ya soltado). El token de concurrencia de «version» cubre lo que cambie hasta el guardado.
        if (expectedConnectionVersion is { } expected)
        {
            SiigoSettingsSupport.EnsureVersion(settings, expected);
        }

        if (settings.CompanyId != companyId)
        {
            settings.AssignCompany(companyId);
            Audit(settings, actorId, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task ReleaseAsync(SiigoSettings settings, Guid actorId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await connections.FindAsync(settings.TenantId, settings.ConnectionId, cancellationToken) is null)
        {
            settingsRepository.Remove(settings);
            return;
        }

        settings.ReleaseCompany();
        Audit(settings, actorId, now);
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
