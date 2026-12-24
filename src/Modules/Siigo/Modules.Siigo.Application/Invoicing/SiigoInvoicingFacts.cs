using Modules.Siigo.Application.Settings;
using Modules.Siigo.Domain;

namespace Modules.Siigo.Application.Invoicing;

/// <summary>
/// Spec 2026-12-15 §2: lo que Siigo le cuenta a Facturación electrónica (el adaptador <c>SiigoInvoicingProvider</c>, en Bootstrapper, lo
/// traduce a <c>IInvoicingProvider</c>; Invoicing no referencia Siigo). Sólo lee.
/// </summary>
public sealed class SiigoInvoicingFacts(
    ISiigoConnectionDirectory connections,
    ISiigoSettingsRepository settingsRepository)
{
    /// <summary>Las conexiones de Siigo del tenant, por nombre.</summary>
    public Task<IReadOnlyList<SiigoConnectionInfo>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        connections.ListByTenantAsync(tenantId, cancellationToken);

    /// <summary>
    /// Por conexión, los pasos del asistente de Siigo que le faltan, en su orden: <c>Credentials</c> (la conexión no está <c>Active</c> ni
    /// <c>Paused</c>: pausar es dejar de facturar, no quita credenciales; una conexión que ya no existe tampoco las tiene),
    /// <c>Document</c>, <c>Taxes</c>, <c>Payments</c> y <c>Sellers</c>. No incluye <c>Company</c> (ahora lo decide Invoicing) ni
    /// <c>Products</c> (opcional). Una conexión sin configuración guardada tiene todo por hacer.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connectionIds);
        var known = (await connections.ListByTenantAsync(tenantId, cancellationToken)).ToDictionary(connection => connection.Id);
        var result = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var connectionId in connectionIds.Distinct())
        {
            List<string> missing = [];
            if (!SiigoSettingsSupport.CredentialsStep(known.GetValueOrDefault(connectionId)).Complete)
            {
                missing.Add(SiigoSetupStep.Credentials.ToString());
            }

            var settings = await settingsRepository.FindAsync(tenantId, connectionId, withVariantLinks: false, cancellationToken)
                ?? SiigoSettings.Create(connectionId, tenantId);
            missing.AddRange(SiigoSettingsReadiness.Evaluate(settings)
                .Where(step => !step.Complete
                    && step.Step is not (SiigoSetupStep.Credentials or SiigoSetupStep.Company or SiigoSetupStep.Products))
                .Select(step => step.Step.ToString()));
            result[connectionId] = missing;
        }

        return result;
    }
}
