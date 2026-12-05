using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure;

/// <summary>
/// Respaldo de <see cref="IOrderStoreNameLookup"/> mientras el composition root no registra el adaptador real (spec 2026-12-05
/// §3.4, que vive en Bootstrapper sobre las conexiones de Integrations): ninguna clave resuelve, así que <c>storeName</c> viaja
/// null, que es lo mismo que la pantalla ve con una conexión borrada. Se registra con <c>TryAdd</c>: el <c>AddScoped</c> del
/// adaptador en Bootstrapper corre después y gana.
/// </summary>
internal sealed class UnresolvedOrderStoreNameLookup : IOrderStoreNameLookup
{
    public Task<IReadOnlyDictionary<string, string>> FindAsync(
        Guid tenantId, OrderSource source, IReadOnlyCollection<string> externalKeys, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
}
