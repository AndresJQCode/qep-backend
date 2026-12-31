using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Purchases.Application;
using Npgsql;
using Qep.Testing;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Tarjeta 943: la campana de quien creó una orden de compra cuando la aprobación del mayorista la confirma. El mensaje se arma con
/// el contrato real de Compras y lo drena el consumidor real. La llave es la orden, nunca el mensaje.
/// </summary>
public sealed class InAppPurchaseApprovedTests
{
    private const string Consumer = "notifications.in-app.purchases";

    [Fact]
    public async Task TheCreatorOfTheOrderGetsOneEntry()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterPurchasesOwnerAsync(factory, connectionString);
        await SeedRoleAsync(connectionString, tenantId, "compras", "purchases.order.read");
        var (creator, _) = await SeedMemberAsync(connectionString, tenantId, "Camila Compradora");
        await SetMembershipAsync(connectionString, creator, "compras", "Active");
        var (colleague, _) = await SeedMemberAsync(connectionString, tenantId, "Carlos Colega");
        await SetMembershipAsync(connectionString, colleague, "compras", "Active");
        var orderId = Guid.CreateVersion7();
        var supplierId = Guid.CreateVersion7();
        var payload = Payload(tenantId, orderId, supplierId, creator);

        var messageId = await InsertOutboxAsync(connectionString, PurchaseOrderWholesaleConfirmedEvent.EventName, payload);
        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(connectionString, tenantId));
        Assert.Equal(creator, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.WholesaleOrderApproved), entry.Kind);
        Assert.Equal(orderId, entry.ResourceId);
        Assert.Equal($"purchase-order-approved:{orderId:D}", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        Assert.Equal(["purchaseOrderId", "purchaseOrderNumber", "supplierId", "withChanges"], KeysOf(entry.Data));
        Assert.Equal(orderId, entry.Data.GetProperty("purchaseOrderId").GetGuid());
        Assert.Equal("OC-0007", entry.Data.GetProperty("purchaseOrderNumber").GetString());
        Assert.Equal(supplierId, entry.Data.GetProperty("supplierId").GetGuid());
        Assert.True(entry.Data.GetProperty("withChanges").GetBoolean());
        var notice = Assert.Single(publisher.Published);
        Assert.Equal((creator, "notificationsChanged"), (notice.MemberId, notice.Kind));

        var again = await InsertOutboxAsync(connectionString, PurchaseOrderWholesaleConfirmedEvent.EventName, payload);
        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, again))!.ProcessedAt);
        Assert.Single(await EntriesAsync(connectionString, tenantId));
        Assert.Single(publisher.Published);
    }

    // Sin membresía activa o sin purchases.order.read no hay aviso y nadie toma su lugar, tampoco el dueño de la empresa.
    [Fact]
    public async Task ACreatorWhoCannotReadPurchaseOrdersGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterPurchasesOwnerAsync(factory, connectionString);
        var (otherTenantId, otherOwnerUserId, _) = await RegisterPurchasesOwnerAsync(factory, connectionString);
        var otherOwner = await MemberIdOfAsync(connectionString, otherTenantId, otherOwnerUserId);
        await SeedRoleAsync(connectionString, tenantId, "compras", "purchases.order.read");
        var (advisor, _) = await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var (suspended, _) = await SeedMemberAsync(connectionString, tenantId, "Suspendido");
        await SetMembershipAsync(connectionString, suspended, "compras", "Suspended");
        var (removed, _) = await SeedMemberAsync(connectionString, tenantId, "Retirado");
        await SetMembershipAsync(connectionString, removed, "compras", "Removed");
        var messageIds = new List<Guid>();
        foreach (var creator in new[] { advisor, suspended, removed, Guid.CreateVersion7(), otherOwner })
        {
            messageIds.Add(await InsertOutboxAsync(
                connectionString,
                PurchaseOrderWholesaleConfirmedEvent.EventName,
                Payload(tenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), creator)));
        }

        await DrainAsync(factory, Consumer);

        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(await EntriesAsync(connectionString, otherTenantId));
        Assert.Empty(publisher.Published);
        foreach (var messageId in messageIds)
        {
            Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
        }
    }

    // El dueño tiene el permiso: sólo el módulo apagado lo deja sin aviso.
    [Fact]
    public async Task ATenantWithPurchasesOffGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);

        var messageId = await InsertOutboxAsync(
            connectionString,
            PurchaseOrderWholesaleConfirmedEvent.EventName,
            Payload(tenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), owner));
        await DrainAsync(factory, Consumer);

        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(publisher.Published);
        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
    }

    [Fact]
    public Task AFailedRecipientReadIsRetried() =>
        AssertRetriedUntilThePortRecoversAsync<IPurchaseNoticeRecipients>(
            Consumer,
            PurchaseOrderWholesaleConfirmedEvent.EventName,
            (tenantId, owner) => Payload(tenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), owner),
            RegisterPurchasesOwnerAsync);

    // La campana no sale por otro canal. El push va en «log» porque en «off» nadie escribe filas; las dos tablas son el push y el
    // WhatsApp o correo de un aviso sin leer.
    [Fact]
    public async Task TheApprovedOrderNeverLeavesTheBell()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new NotificationsApiFactory(
            connectionString,
            settings: new Dictionary<string, string> { ["Notifications:Push:Provider"] = "log" },
            configureServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker);
        var (tenantId, ownerUserId, _) = await RegisterPurchasesOwnerAsync(factory, connectionString);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        await InsertOutboxAsync(
            connectionString,
            PurchaseOrderWholesaleConfirmedEvent.EventName,
            Payload(tenantId, Guid.CreateVersion7(), Guid.CreateVersion7(), owner));

        await DrainAsync(factory, Consumer);

        Assert.Single(await EntriesAsync(connectionString, tenantId));
        Assert.Equal(0L, await CountAsync(connectionString, "notifications.push_deliveries", tenantId));
        Assert.Equal(0L, await CountAsync(connectionString, "notifications.task_notice_escalations", tenantId));
    }

    private static async Task<long> CountAsync(string connectionString, string table, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE tenant_id = @tenant", connection);
        command.Parameters.AddWithValue("tenant", tenantId);
        return (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static string Payload(Guid tenantId, Guid purchaseOrderId, Guid supplierId, Guid createdByMemberId) =>
        JsonSerializer.Serialize(new PurchaseOrderWholesaleConfirmedEvent(
            tenantId, purchaseOrderId, "OC-0007", supplierId, createdByMemberId, withChanges: true, DateTimeOffset.UtcNow));
}
