using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.Api;

/// <summary>Spec 909: quién puede escuchar al restaurante en el hub global. La decisión vive en
/// <see cref="RestaurantRealtimeAccess"/>. Sin presencia.</summary>
internal sealed class RestaurantRealtimeAuthorizer(RestaurantRealtimeAccess access) : IRealtimeTopicAuthorizer
{
    public string Prefix => RestaurantRealtimeTopics.Prefix;

    public string ForbiddenCode => RestaurantRealtimeAccess.ForbiddenCode;

    public Task<bool> CanSubscribeAsync(Guid tenantId, Guid memberId, string topic, CancellationToken cancellationToken) =>
        access.CanSubscribeAsync(tenantId, memberId, topic, cancellationToken);

    public Task<bool> CanSetPresenceAsync(Guid tenantId, Guid memberId, string topic, CancellationToken cancellationToken) =>
        Task.FromResult(false);
}

public static class RestaurantRealtimeExtensions
{
    /// <summary>Se registra desde <c>Program</c> (Bootstrapper no referencia <c>Pos.Api</c>), como el de Bodegas.</summary>
    public static IServiceCollection AddRestaurantRealtimeAuthorizer(this IServiceCollection services)
    {
        services.TryAddScoped<RestaurantRealtimeAccess>();
        services.AddScoped<IRealtimeTopicAuthorizer, RestaurantRealtimeAuthorizer>();
        return services;
    }
}
