using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec WMS 2026-11-28 §4.4: las tres entradas de campana de una tarea sólo sirven <c>taskId</c>, <c>taskNumber</c> y
/// <c>warehouseId</c>, <c>null</c> si falta alguna, y nada más de lo que el consumidor haya guardado.</summary>
public sealed class InAppWmsTaskKindsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static async Task<JsonElement> DataOfAsync(InAppNotificationKind kind, string storedData)
    {
        var entry = InAppNotification.Create(Tenant, Guid.CreateVersion7(), kind, null, storedData, "k", null, DateTimeOffset.UtcNow);
        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        Assert.Equal(kind.ToString(), dtos[0].Kind);
        return dtos[0].Data;
    }

    [Theory]
    [InlineData(InAppNotificationKind.WmsTaskAssigned)]
    [InlineData(InAppNotificationKind.WmsTaskUnassigned)]
    [InlineData(InAppNotificationKind.WmsTaskUrgent)]
    public async Task WmsTaskKindsServeOnlyTaskIdTaskNumberAndWarehouseId(InAppNotificationKind kind)
    {
        var taskId = Guid.CreateVersion7();
        var warehouseId = Guid.CreateVersion7();

        var data = await DataOfAsync(kind, JsonSerializer.Serialize(new
        {
            taskId,
            taskNumber = "TSK-20261128-0001",
            warehouseId,
            quantity = 12,
            locationCode = "A-01-02",
            productName = "Café",
        }));

        Assert.Equal(
            ["taskId", "taskNumber", "warehouseId"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(taskId, data.GetProperty("taskId").GetGuid());
        Assert.Equal("TSK-20261128-0001", data.GetProperty("taskNumber").GetString());
        Assert.Equal(warehouseId, data.GetProperty("warehouseId").GetGuid());
    }

    [Theory]
    [InlineData(InAppNotificationKind.WmsTaskAssigned)]
    [InlineData(InAppNotificationKind.WmsTaskUnassigned)]
    [InlineData(InAppNotificationKind.WmsTaskUrgent)]
    public async Task MapperKeysAreAlwaysPresentNullWhenMissing(InAppNotificationKind kind)
    {
        var data = await DataOfAsync(kind, "{}");

        Assert.Equal(
            ["taskId", "taskNumber", "warehouseId"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.All(data.EnumerateObject(), property => Assert.Equal(JsonValueKind.Null, property.Value.ValueKind));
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
