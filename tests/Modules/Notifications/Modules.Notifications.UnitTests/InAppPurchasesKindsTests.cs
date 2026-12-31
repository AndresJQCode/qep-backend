using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Tarjeta 943: la entrada de una orden de compra aprobada por el mayorista sirve las cuatro claves del contrato, con el
/// nombre que el proveedor tiene al leerla.</summary>
public sealed class InAppPurchasesKindsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();
    private static readonly Guid Order = Guid.CreateVersion7();
    private static readonly Guid Supplier = Guid.CreateVersion7();

    [Fact]
    public async Task TheApprovedOrderServesItsFourKeysWithTheSupplierNameOfToday()
    {
        var data = await DataOfAsync(
            InAppNotificationKind.WholesaleOrderApproved,
            new SupplierNames(new Dictionary<Guid, string> { [Supplier] = "Mayorista Central" }));

        Assert.Equal(
            ["purchaseOrderId", "purchaseOrderNumber", "supplierName", "withChanges"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(Order, data.GetProperty("purchaseOrderId").GetGuid());
        Assert.Equal("OC-0007", data.GetProperty("purchaseOrderNumber").GetString());
        Assert.Equal("Mayorista Central", data.GetProperty("supplierName").GetString());
        Assert.Equal(JsonValueKind.True, data.GetProperty("withChanges").ValueKind);
    }

    [Fact]
    public async Task ASupplierThatIsGoneHasANullName()
    {
        var data = await DataOfAsync(InAppNotificationKind.WholesaleOrderApproved, new SupplierNames([]));

        Assert.Equal(JsonValueKind.Null, data.GetProperty("supplierName").ValueKind);
    }

    [Fact]
    public async Task AnotherKindDoesNotAskForSupplierNames()
    {
        var data = await DataOfAsync(InAppNotificationKind.ExportFailed, new SupplierNames(null));

        Assert.True(data.TryGetProperty("exportKind", out _));
    }

    private static async Task<JsonElement> DataOfAsync(InAppNotificationKind kind, IInAppNotificationNames names)
    {
        var stored = JsonSerializer.Serialize(new
        {
            purchaseOrderId = Order,
            purchaseOrderNumber = "OC-0007",
            supplierId = Supplier,
            withChanges = true,
            total = 25000,
        });
        var entry = InAppNotification.Create(Tenant, Guid.CreateVersion7(), kind, Order, stored, "k", null, DateTimeOffset.UtcNow);
        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, names, DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        return dtos[0].Data;
    }

    // Sin diccionario, preguntar por proveedores es un fallo de la prueba.
    private sealed class SupplierNames(Dictionary<Guid, string>? names) : IInAppNotificationNames
    {
        public Task<IReadOnlyDictionary<Guid, string>> MemberNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        public Task<IReadOnlyDictionary<Guid, string>> ConversationContactNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        public Task<IReadOnlyDictionary<Guid, string>> SupplierNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> supplierIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                names ?? throw new InvalidOperationException("No supplier name was expected."));
    }
}
