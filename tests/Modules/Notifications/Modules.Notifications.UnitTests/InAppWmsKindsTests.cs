using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec WMS 2026-11-28 §2: la entrada de la campana de un evento de inventario detenido sólo sirve las tres claves de su tipo,
/// <c>null</c> si falta alguna, y nunca el error ni el nombre del evento.</summary>
public sealed class InAppWmsKindsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static async Task<JsonElement> DataOfAsync(string storedData)
    {
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.WmsInventoryEventStopped, null, storedData, "k", null, DateTimeOffset.UtcNow);
        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        Assert.Equal("WmsInventoryEventStopped", dtos[0].Kind);
        return dtos[0].Data;
    }

    [Fact]
    public async Task MapperKeysAreAlwaysPresentNullWhenMissing()
    {
        var data = await DataOfAsync("{}");

        Assert.Equal(
            ["documentId", "documentType", "stopId"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.All(data.EnumerateObject(), property => Assert.Equal(JsonValueKind.Null, property.Value.ValueKind));
    }

    [Fact]
    public async Task MapperServesOnlyTheKeysOfTheKind()
    {
        var stopId = Guid.CreateVersion7();
        var documentId = Guid.CreateVersion7();

        var data = await DataOfAsync(JsonSerializer.Serialize(new
        {
            stopId,
            documentType = "Order",
            documentId,
            errorMessage = "internal detail",
            eventName = "quotations.order.created.v1",
        }));

        Assert.Equal(stopId, data.GetProperty("stopId").GetGuid());
        Assert.Equal("Order", data.GetProperty("documentType").GetString());
        Assert.Equal(documentId, data.GetProperty("documentId").GetGuid());
        Assert.False(data.TryGetProperty("errorMessage", out _));
        Assert.False(data.TryGetProperty("eventName", out _));
    }

    private sealed class NoNames : IInAppNotificationNames
    {
        public Task<IReadOnlyDictionary<Guid, string>> MemberNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        public Task<IReadOnlyDictionary<Guid, string>> ConversationContactNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        public Task<IReadOnlyDictionary<Guid, string>> SupplierNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
