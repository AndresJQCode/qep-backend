using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Wms.Application;
using Modules.Wms.Domain;

namespace Modules.Wms.Api;

/// <summary>
/// Spec 2026-11-28 §4.3: quién puede escuchar a Bodegas en el hub global (<c>wms:warehouse:{id}</c>, el tablero en vivo de la consola,
/// G-10). La decisión vive en <see cref="WmsRealtimeAccess"/> (Application) y se resuelve de la base para el miembro de la conexión, porque
/// el hub no tiene claims de la petición para un <c>Subscribe</c> que llega mucho después del apretón. Sin presencia: no hay «quién está
/// mirando» en este tópico.
/// </summary>
internal sealed class WmsRealtimeAuthorizer(WmsRealtimeAccess access) : IRealtimeTopicAuthorizer
{
    public string Prefix => WmsRealtimeTopics.Prefix;

    public string ForbiddenCode => WmsErrorCodes.RealtimeTopicForbidden;

    public Task<bool> CanSubscribeAsync(Guid tenantId, Guid memberId, string topic, CancellationToken cancellationToken) =>
        access.CanSubscribeAsync(tenantId, memberId, topic, cancellationToken);

    public Task<bool> CanSetPresenceAsync(Guid tenantId, Guid memberId, string topic, CancellationToken cancellationToken) =>
        Task.FromResult(false);
}

public static class WmsRealtimeExtensions
{
    /// <summary>Scoped, como la invocación del hub que lo resuelve: lee módulo, roles y bodega por llamada. Se registra desde
    /// <c>Program</c> (Bootstrapper no referencia <c>Wms.Api</c>), como el de Mensajería.</summary>
    public static IServiceCollection AddWmsRealtimeAuthorizer(this IServiceCollection services)
    {
        services.TryAddScoped<WmsRealtimeAccess>();
        services.AddScoped<IRealtimeTopicAuthorizer, WmsRealtimeAuthorizer>();
        return services;
    }
}
