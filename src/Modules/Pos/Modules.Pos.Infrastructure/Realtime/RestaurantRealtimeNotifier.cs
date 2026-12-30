using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.Logging;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.Infrastructure.Realtime;

/// <summary>
/// Spec 909: publica <c>{ checkId }</c> en el tópico del salón o de la cocina; la pantalla relee con su propia autorización. Se
/// traga cualquier fallo, porque lo que anuncia ya quedó guardado; el log lleva sólo ids.
/// </summary>
internal sealed partial class RestaurantRealtimeNotifier(
    IRealtimePublisher publisher, ILogger<RestaurantRealtimeNotifier> logger) : IRestaurantRealtime
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "The realtime notice {Kind} of check {CheckId} of tenant {TenantId} could not be published.")]
    private static partial void LogNoticeFailed(ILogger logger, string kind, Guid? checkId, Guid tenantId, Exception exception);

    public Task FloorChangedAsync(Guid tenantId, Guid? checkId) =>
        PublishAsync(tenantId, RestaurantRealtimeTopics.Floor, RestaurantRealtimeEvents.FloorChanged, checkId);

    public Task KitchenChangedAsync(Guid tenantId, Guid? checkId) =>
        PublishAsync(tenantId, RestaurantRealtimeTopics.Kitchen, RestaurantRealtimeEvents.KitchenChanged, checkId);

    private async Task PublishAsync(Guid tenantId, string topic, string kind, Guid? checkId)
    {
        try
        {
            await publisher.PublishAsync(tenantId, topic, kind, new { checkId }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogNoticeFailed(logger, kind, checkId, tenantId, exception);
        }
    }
}
