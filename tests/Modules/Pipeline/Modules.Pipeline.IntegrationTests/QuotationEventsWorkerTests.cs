using System.Net.Http.Json;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Pipeline.Application;
using Modules.Pipeline.Domain;
using Modules.Pipeline.Infrastructure.Messaging;
using Modules.Pipeline.Infrastructure.Persistence;
using Qep.Testing;
using static Modules.Pipeline.IntegrationTests.PipelineApiHarness;

namespace Modules.Pipeline.IntegrationTests;

/// <summary>Spec 2026-10-13 §4.4, §4.5, D6 y P12 del plan: el worker consume los tres eventos con reclamo e inbox propio, cada uno
/// una sola vez, y guarda el efecto, el historial y la auditoría en el mismo SaveChanges que el inbox.</summary>
public sealed class QuotationEventsWorkerTests
{
    private const string Sent = "quotations.quotation.sent.v1";
    private const string Converted = "quotations.quotation.converted.v1";
    private const string Deleted = "quotations.quotation.deleted.v1";
    private const string ProjectApproved = "quotations.project-quotation.approved.v1";
    private const string OrderCreated = "quotations.order.created.v1";
    private const string Cancelled = "quotations.order.cancelled.v1";
    private const string OrderDeleted = "quotations.order.deleted.v1";

    private static object SentPayload(Guid tenantId, Guid quotationId, Guid clientId, decimal total = 1_000m) => new
    {
        tenantId,
        quotationId,
        quotationNumber = "COT-0001",
        clientId,
        advisorMemberId = Guid.CreateVersion7(),
        total,
        currency = "COP",
        occurredAt = DateTimeOffset.UtcNow,
    };

    private static object ConvertedPayload(Guid tenantId, Guid quotationId, Guid clientId, Guid orderId) => new
    {
        tenantId,
        quotationId,
        quotationNumber = "COT-0001",
        clientId,
        advisorMemberId = Guid.CreateVersion7(),
        total = 1_000m,
        currency = "COP",
        occurredAt = DateTimeOffset.UtcNow,
        orderId,
        orderNumber = "PED-0001",
    };

    private static Task<string> StageOfAsync(string connectionString, Guid tenantId, Guid customerId) =>
        ScalarAsync<string>(connectionString,
            "SELECT s.name FROM pipeline.deals d JOIN pipeline.stages s ON s.id = d.stage_id WHERE d.tenant_id = @t AND d.customer_id = @c",
            ("t", tenantId), ("c", customerId));

    [Fact]
    public async Task SentConvertedAndCancelledFlowThroughTheWorker()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();

        await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, quotationId, customerId));
        await DrainQuotationEventsAsync(factory);
        var afterSent = await StageOfAsync(connectionString, tenant.TenantId, customerId);
        await InsertOutboxAsync(connectionString, Converted, ConvertedPayload(tenant.TenantId, quotationId, customerId, orderId));
        await DrainQuotationEventsAsync(factory);
        var afterConverted = await StageOfAsync(connectionString, tenant.TenantId, customerId);
        await InsertOutboxAsync(connectionString, Cancelled, new { tenantId = tenant.TenantId, orderId, quotationId, occurredAt = DateTimeOffset.UtcNow });
        await DrainQuotationEventsAsync(factory);

        Assert.Equal(("Cotizado", "Ganado"), (afterSent, afterConverted));
        Assert.Equal("Cotizado", await StageOfAsync(connectionString, tenant.TenantId, customerId));
        Assert.Equal(3L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL"));
        Assert.Equal(4L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_stage_history WHERE tenant_id = @t AND actor_kind = 'System'", ("t", tenant.TenantId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'pipeline.deal.reopened' AND actor_type = 'System'", ("t", tenant.TenantId)));
    }

    // Spec 2026-12-15 de aprobación (CA-3): una cotización de proyecto aprobada a mano gana el negocio sin pedido. La foto queda
    // Approved (el CHECK la admite), el mensaje queda procesado y el detalle del negocio la muestra sin pedido.
    [Fact]
    public async Task AnApprovedProjectQuotationWinsItsDealThroughTheWorker()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var advisorId = await OwnerMembershipIdAsync(connectionString, tenant);
        var quotationId = Guid.CreateVersion7();

        await InsertOutboxAsync(connectionString, ProjectApproved, new
        {
            tenantId = tenant.TenantId,
            quotationId,
            quotationNumber = "COT-0001",
            clientId = customerId,
            advisorMemberId = advisorId,
            total = 78_830_000m,
            currency = "COP",
            occurredAt = DateTimeOffset.UtcNow,
        });
        await DrainQuotationEventsAsync(factory);

        Assert.Equal("Ganado", await StageOfAsync(connectionString, tenant.TenantId, customerId));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_quotations WHERE tenant_id = @t AND quotation_id = @q AND status = 'Approved' AND order_id IS NULL AND deal_id IS NOT NULL",
            ("t", tenant.TenantId), ("q", quotationId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL"));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'pipeline.deal.won' AND actor_type = 'System'", ("t", tenant.TenantId)));
        var dealId = await ScalarAsync<Guid>(connectionString,
            "SELECT id FROM pipeline.deals WHERE tenant_id = @t AND customer_id = @c", ("t", tenant.TenantId), ("c", customerId));
        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{PipelineUrl(tenant.TenantId)}/deals/{dealId}");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        await ApiEvidence.WriteAsync("pipeline_deal_won_by_approved_quotation.json", request, null, response);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var detail = (await response.Content.ReadFromJsonAsync<DealDetailDto>(TestContext.Current.CancellationToken))!;
        Assert.Equal(("Won", (decimal?)78_830_000m), (detail.StageKind, detail.Amount));
        var linked = Assert.Single(detail.Quotations);
        Assert.Equal((quotationId, "Approved", (Guid?)null, false), (linked.QuotationId, linked.Status, linked.OrderId, linked.OrderCancelled));
    }

    // Tarjeta 604: eliminar una cotización por el outbox. El negocio queda (sin etapa nueva ni monto distinto), sin la cotización ni como
    // principal ni como candidata a enlazar; entregar el mismo evento otra vez no cambia nada.
    [Fact]
    public async Task ADeletedQuotationLeavesItsDealThroughTheWorker()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var quotationId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, quotationId, customerId, 1_500m));
        await DrainQuotationEventsAsync(factory);
        Assert.Equal("Cotizado", await StageOfAsync(connectionString, tenant.TenantId, customerId));
        var dealId = await ScalarAsync<Guid>(connectionString,
            "SELECT id FROM pipeline.deals WHERE tenant_id = @t AND customer_id = @c", ("t", tenant.TenantId), ("c", customerId));

        await InsertOutboxAsync(connectionString, Deleted, new { tenantId = tenant.TenantId, quotationId, occurredAt = DateTimeOffset.UtcNow });
        await DrainQuotationEventsAsync(factory);
        var inboxAfterFirst = await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL");
        var auditAfterFirst = await CountAsync(connectionString,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'pipeline.deal.quotation_unlinked'", ("t", tenant.TenantId));
        await DrainQuotationEventsAsync(factory);

        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        using var response = await client.GetAsync($"{PipelineUrl(tenant.TenantId)}/deals/{dealId}", TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var detail = (await response.Content.ReadFromJsonAsync<DealDetailDto>(TestContext.Current.CancellationToken))!;
        Assert.Empty(detail.Quotations);
        Assert.Empty(detail.UnlinkedCustomerQuotations);
        Assert.Null(detail.PrimaryQuotationId);
        Assert.Equal(("Cotizado", (decimal?)1_500m), (detail.StageName, detail.Amount));
        Assert.Equal(2L, inboxAfterFirst);
        Assert.Equal(1L, auditAfterFirst);
        Assert.Equal(0L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_quotations WHERE tenant_id = @t AND quotation_id = @q", ("t", tenant.TenantId), ("q", quotationId)));
        Assert.Equal(inboxAfterFirst, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL"));
    }

    // Spec 2026-10-15 §7: un pedido sin cotización crea el negocio ganado con su foto, y su anulación lo reabre.
    [Fact]
    public async Task AnOrderWithoutQuotationAndItsCancellationFlowThroughTheWorker()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();

        await InsertOutboxAsync(connectionString, OrderCreated, new
        {
            tenantId = tenant.TenantId,
            orderId,
            orderNumber = "PED-0001",
            clientId = customerId,
            advisorMemberId = Guid.CreateVersion7(),
            total = 500m,
            currency = "COP",
            source = "Shopify",
            quotationId = (Guid?)null,
            occurredAt = DateTimeOffset.UtcNow,
        });
        await DrainQuotationEventsAsync(factory);
        var afterCreated = await StageOfAsync(connectionString, tenant.TenantId, customerId);
        await InsertOutboxAsync(connectionString, Cancelled,
            new { tenantId = tenant.TenantId, orderId, quotationId = (Guid?)null, source = "Shopify", occurredAt = DateTimeOffset.UtcNow });
        await DrainQuotationEventsAsync(factory);

        Assert.Equal("Ganado", afterCreated);
        Assert.NotEqual("Ganado", await StageOfAsync(connectionString, tenant.TenantId, customerId));
        Assert.Equal("Order", await ScalarAsync<string>(connectionString,
            "SELECT source FROM pipeline.deals WHERE tenant_id = @t AND customer_id = @c", ("t", tenant.TenantId), ("c", customerId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_orders WHERE tenant_id = @t AND order_id = @o AND deal_id IS NOT NULL AND cancelled_at IS NOT NULL AND source = 'Shopify'",
            ("t", tenant.TenantId), ("o", orderId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'pipeline.deal.order_linked' AND actor_type = 'System'", ("t", tenant.TenantId)));
    }

    // Tarjeta 606: eliminar un pedido por el outbox. El negocio queda ganado y con su monto, sin el pedido ni como enlazado ni como
    // candidato a enlazar; volver a drenar no cambia nada.
    [Fact]
    public async Task ADeletedOrderLeavesItsDealThroughTheWorker()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var advisorId = await OwnerMembershipIdAsync(connectionString, tenant);
        var orderId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, OrderCreated, new
        {
            tenantId = tenant.TenantId,
            orderId,
            orderNumber = "PED-0001",
            clientId = customerId,
            advisorMemberId = advisorId,
            total = 500m,
            currency = "COP",
            source = "Manual",
            quotationId = (Guid?)null,
            occurredAt = DateTimeOffset.UtcNow,
        });
        await DrainQuotationEventsAsync(factory);
        Assert.Equal("Ganado", await StageOfAsync(connectionString, tenant.TenantId, customerId));
        var dealId = await ScalarAsync<Guid>(connectionString,
            "SELECT id FROM pipeline.deals WHERE tenant_id = @t AND customer_id = @c", ("t", tenant.TenantId), ("c", customerId));

        await InsertOutboxAsync(connectionString, OrderDeleted,
            new { tenantId = tenant.TenantId, orderId, quotationId = (Guid?)null, version = 2L, occurredAt = DateTimeOffset.UtcNow });
        await DrainQuotationEventsAsync(factory);
        await DrainQuotationEventsAsync(factory);

        using var client = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId, ManagePermissions);
        using var response = await client.GetAsync($"{PipelineUrl(tenant.TenantId)}/deals/{dealId}", TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var detail = (await response.Content.ReadFromJsonAsync<DealDetailDto>(TestContext.Current.CancellationToken))!;
        Assert.Empty(detail.Orders);
        Assert.Empty(detail.UnlinkedCustomerOrders);
        Assert.Equal(("Ganado", (decimal?)500m), (detail.StageName, detail.Amount));
        Assert.Equal(2L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL"));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM audit.entries WHERE tenant_id = @t AND action = 'pipeline.deal.order_unlinked' AND actor_type = 'System'",
            ("t", tenant.TenantId)));
    }

    // Tarjeta 719: un created que falló y se reintenta después del deleted no vuelve a enlazar el pedido.
    [Fact]
    public async Task ACreatedRetriedAfterTheDeletedLeavesNoOrder()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var advisorId = await OwnerMembershipIdAsync(connectionString, tenant);
        var orderId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, OrderDeleted, OrderDeletedPayload(tenant.TenantId, orderId), orderId);
        await DrainQuotationEventsAsync(factory);

        await InsertOutboxAsync(connectionString, OrderCreated, OrderCreatedPayload(tenant.TenantId, orderId, customerId, advisorId));
        await DrainQuotationEventsAsync(factory);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deal_orders WHERE tenant_id = @t", ("t", tenant.TenantId)));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE tenant_id = @t", ("t", tenant.TenantId)));
        Assert.Equal(2L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL"));
    }

    // Tarjeta 719 y 606 DP-3: la cotización se gana igual, sin el pedido que ya no existe.
    [Fact]
    public async Task AConvertedRetriedAfterTheDeletedLeavesNoOrder()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, OrderDeleted, OrderDeletedPayload(tenant.TenantId, orderId, quotationId), orderId);
        await DrainQuotationEventsAsync(factory);

        await InsertOutboxAsync(connectionString, Converted, ConvertedPayload(tenant.TenantId, quotationId, customerId, orderId));
        await DrainQuotationEventsAsync(factory);

        Assert.Equal("Ganado", await StageOfAsync(connectionString, tenant.TenantId, customerId));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_quotations WHERE tenant_id = @t AND quotation_id = @q AND status = 'Converted' AND order_id IS NULL AND deal_id IS NOT NULL",
            ("t", tenant.TenantId), ("q", quotationId)));
    }

    // Tarjeta 719: la marca de «eliminado» es del tenant; un deleted de otro con el mismo id de pedido no la pone.
    [Fact]
    public async Task ADeletedOfAnotherTenantDoesNotMarkTheOrder()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var advisorId = await OwnerMembershipIdAsync(connectionString, tenant);
        var orderId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, OrderDeleted, OrderDeletedPayload(Guid.CreateVersion7(), orderId), orderId);
        await DrainQuotationEventsAsync(factory);

        await InsertOutboxAsync(connectionString, OrderCreated, OrderCreatedPayload(tenant.TenantId, orderId, customerId, advisorId));
        await DrainQuotationEventsAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_orders WHERE tenant_id = @t AND order_id = @o", ("t", tenant.TenantId), ("o", orderId)));
    }

    // Tarjeta 719: el candado es de transacción; sin una, se soltaría al terminar la sentencia y no ordenaría nada.
    [Fact]
    public async Task TheOrderGateDemandsATransaction()
    {
        await using var lease = await RentAsync();
        await using var scope = lease.Factory.Services.CreateAsyncScope();
        var gate = scope.ServiceProvider.GetRequiredService<IOrderDeletionGate>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => gate.EnterAsync(Guid.CreateVersion7(), Guid.CreateVersion7(), TestContext.Current.CancellationToken));
    }

    // Tarjeta 719: el deleted que se procesa a la vez que el created espera en el candado del pedido y, al entrar, ve la foto.
    [Fact]
    public async Task ADeletedWaitsForAConcurrentCreatedAndClearsIt()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder, y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var factory = new QepApiFactory(connectionString, hostedServices: false);
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var advisorId = await OwnerMembershipIdAsync(connectionString, tenant);
        var orderId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, OrderCreated, OrderCreatedPayload(tenant.TenantId, orderId, customerId, advisorId));

        var deletedWaited = await DeleteWhileApplyingAsync(factory, connectionString, OrderDeletedPayload(tenant.TenantId, orderId), orderId);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deal_orders WHERE tenant_id = @t", ("t", tenant.TenantId)));
        Assert.True(deletedWaited, "El deleted no esperó el candado del pedido.");
    }

    [Fact]
    public async Task ADeletedWaitsForAConcurrentConvertedAndClearsIt()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder, y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var factory = new QepApiFactory(connectionString, hostedServices: false);
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var (customerId, _) = await SeedCustomerAsync(factory, tenant.TenantId, "Laura");
        var quotationId = Guid.CreateVersion7();
        var orderId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, Converted, ConvertedPayload(tenant.TenantId, quotationId, customerId, orderId));

        var deletedWaited = await DeleteWhileApplyingAsync(
            factory, connectionString, OrderDeletedPayload(tenant.TenantId, orderId, quotationId), orderId);

        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_quotations WHERE tenant_id = @t AND quotation_id = @q AND order_id IS NULL",
            ("t", tenant.TenantId), ("q", quotationId)));
        Assert.True(deletedWaited, "El deleted no esperó el candado del pedido.");
    }

    // Deja pausado el mensaje pendiente con el candado del pedido tomado, procesa el deleted en otra réplica y sólo entonces lo suelta.
    // Devuelve si el deleted quedó esperando el candado.
    private static async Task<bool> DeleteWhileApplyingAsync(
        QepApiFactory factory, string connectionString, object deletedPayload, Guid orderId)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var hooked = WithProvisionerHook(factory, async () =>
        {
            paused.TrySetResult();
            await resume.Task;
        });
        _ = hooked.Services;
        var first = Task.Run(() => DrainQuotationEventsAsync(hooked), cancellationToken);
        var waited = false;
        Task second;
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            await InsertOutboxAsync(connectionString, OrderDeleted, deletedPayload, orderId);
            var replica = new QuotationEventsProcessor(
                factory.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<QuotationEventsProcessor>.Instance);
            second = Task.Run(() => replica.ProcessBatchAsync(cancellationToken), cancellationToken);

            // Hasta verlo en la fila del candado o hasta que termine sin haber esperado.
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (!waited && !second.IsCompleted && DateTime.UtcNow < deadline)
            {
                waited = await CountAsync(connectionString,
                    "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND classid = @n::oid AND NOT granted",
                    ("n", AdvisoryLockNamespaces.PipelineOrder)) == 1;
                if (!waited)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
                }
            }
        }
        finally
        {
            resume.TrySetResult();
        }

        await Task.WhenAll(first, second);
        Assert.Equal(2L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events' AND processed_at IS NOT NULL"));
        return waited;
    }

    private static object OrderCreatedPayload(Guid tenantId, Guid orderId, Guid clientId, Guid advisorMemberId) => new
    {
        tenantId,
        orderId,
        orderNumber = "PED-0001",
        clientId,
        advisorMemberId,
        total = 500m,
        currency = "COP",
        source = "Manual",
        quotationId = (Guid?)null,
        occurredAt = DateTimeOffset.UtcNow,
    };

    private static object OrderDeletedPayload(Guid tenantId, Guid orderId, Guid? quotationId = null) =>
        new { tenantId, orderId, quotationId, version = 2L, occurredAt = DateTimeOffset.UtcNow };

    // Review Focus 1: el mismo mensaje dos veces no duplica el negocio.
    [Fact]
    public async Task AMessageIsAppliedOnceEvenIfDrainedTwice()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, Guid.CreateVersion7(), customerId));

        await DrainQuotationEventsAsync(factory);
        await DrainQuotationEventsAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE customer_id = @c", ("c", customerId)));
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.inbox_messages WHERE processed_at IS NOT NULL"));
    }

    [Fact]
    public async Task AMalformedPayloadIsMarkedProcessedWithoutEffect()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        var messageId = await InsertOutboxAsync(connectionString, Sent, new { tenantId = "nope" });

        await DrainQuotationEventsAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE message_id = @id AND processed_at IS NOT NULL", ("id", messageId)));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals"));
    }

    // P12: sin la capacidad, procesado sin efecto; activarla después no rellena el pasado.
    [Fact]
    public async Task ATenantWithoutTheCapabilityIsProcessedWithoutEffect()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, Guid.CreateVersion7(), Guid.CreateVersion7()));

        await DrainQuotationEventsAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        await DrainQuotationEventsAsync(factory);

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.inbox_messages WHERE processed_at IS NOT NULL"));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals"));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deal_quotations"));
    }

    // Dos pods leyendo el mismo outbox: el reclamo por consumidor deja un solo ganador.
    [Fact]
    public async Task TwoReplicasApplyAMessageOnce()
    {
        await using var lease = await RentAsync();
        var database = lease.Database;
        var connectionString = database.GetConnectionString();
        var factory = lease.Factory;
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        var quotationId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, quotationId, customerId));
        var scopes = factory.Services.GetRequiredService<IServiceScopeFactory>();
        var first = new QuotationEventsProcessor(scopes, NullLogger<QuotationEventsProcessor>.Instance);
        var second = new QuotationEventsProcessor(scopes, NullLogger<QuotationEventsProcessor>.Instance);

        await Task.WhenAll(
            first.ProcessBatchAsync(TestContext.Current.CancellationToken),
            second.ProcessBatchAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE customer_id = @c", ("c", customerId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.deal_quotations WHERE quotation_id = @q", ("q", quotationId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE message_id = @id AND processed_at IS NOT NULL AND attempts = 1",
            ("id", messageId)));
    }

    // Mientras se aplica, el reclamo es el fijo de 2 minutos: un proceso lento no deja que otra réplica tome el mensaje.
    [Fact]
    public async Task TheClaimLastsTheFixedLeaseWhileAMessageIsApplied()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder, y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var factory = new QepApiFactory(connectionString, hostedServices: false);
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, Guid.CreateVersion7(), customerId));
        DateTime? claimedUntil = null;
        await using var hooked = WithProvisionerHook(factory, async () => claimedUntil = await ScalarAsync<DateTime>(connectionString,
            "SELECT claimed_until AT TIME ZONE 'UTC' FROM pipeline.inbox_messages WHERE consumer = 'pipeline.quotation-events'"));
        _ = hooked.Services;
        var startedAt = DateTime.UtcNow;

        await DrainQuotationEventsAsync(hooked);

        Assert.True(claimedUntil >= startedAt + TimeSpan.FromMinutes(2) - TimeSpan.FromSeconds(1), $"claimed_until = {claimedUntil:O}");
        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE customer_id = @c", ("c", customerId)));
    }

    // El reclamo venció a mitad y otra réplica ya terminó el mensaje: la marca condicional lanza y el negocio se deshace.
    [Fact]
    public async Task AMessageFinishedByAnotherReplicaMidwayRollsBackItsDeal()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder, y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var factory = new QepApiFactory(connectionString, hostedServices: false);
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, Guid.CreateVersion7(), customerId));
        await using var hooked = WithProvisionerHook(factory, async () => Assert.Equal(1, await ExecuteAsync(connectionString,
            "UPDATE pipeline.inbox_messages SET processed_at = now() WHERE message_id = @id", ("id", messageId))));

        await DrainQuotationEventsAsync(hooked);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE customer_id = @c", ("c", customerId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE message_id = @id AND processed_at IS NOT NULL AND attempts = 1",
            ("id", messageId)));
    }

    // Corre <paramref name="whileProcessing"/> con el mensaje ya reclamado, cuando el aplicador llama al aprovisionador. En created y converted
    // la puerta del pedido va antes, así que ahí el candado ya está tomado: las pruebas concurrentes dependen de eso.
    private static WebApplicationFactory<Program> WithProvisionerHook(QepApiFactory factory, Func<Task> whileProcessing) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var real = services.Single(descriptor => descriptor.ServiceType == typeof(IPipelineProvisioner));
            services.Remove(real);
            services.AddScoped<IPipelineProvisioner>(provider => new HookedProvisioner(
                whileProcessing, (IPipelineProvisioner)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!)));
        }));

    private sealed class HookedProvisioner(Func<Task> whileProcessing, IPipelineProvisioner inner) : IPipelineProvisioner
    {
        public async Task<SalesPipeline> EnsureAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            await whileProcessing();
            return await inner.EnsureAsync(tenantId, cancellationToken);
        }
    }

    [Fact]
    public async Task AFailedMessageWaitsForTheRetryCurveAndIsRetriedWhenItExpires()
    {
        // Host propio, fuera del pool: deriva el host con WithWebHostBuilder, y un par del pool tiene un solo host.
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var factory = new QepApiFactory(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        await EnablePipelineAsync(connectionString, tenant.TenantId);
        var customerId = Guid.CreateVersion7();
        var messageId = await InsertOutboxAsync(connectionString, Sent, SentPayload(tenant.TenantId, Guid.CreateVersion7(), customerId));
        var failure = new FirstSaveFailure();
        await using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IPipelineUnitOfWork>(provider => new FailingUnitOfWork(
                new PipelineUnitOfWork(provider.GetRequiredService<PipelineDbContext>()), failure))));
        // El arranque del host derivado queda fuera de la medición del reclamo.
        _ = failing.Services;
        const string pending =
            "SELECT count(*) FROM pipeline.inbox_messages WHERE message_id = @id AND processed_at IS NULL AND attempts = 1";

        var before = DateTime.UtcNow;
        await DrainQuotationEventsAsync(failing);

        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE customer_id = @c", ("c", customerId)));
        Assert.Equal(1L, await CountAsync(connectionString, pending, ("id", messageId)));
        var claimedUntil = await ScalarAsync<DateTime>(connectionString,
            "SELECT claimed_until FROM pipeline.inbox_messages WHERE message_id = @id", ("id", messageId));
        // Espera tras la primera falla: 5 s. El margen cubre lo que tarda la pasada y sigue lejos de los 30 s de la segunda.
        Assert.InRange(claimedUntil, before + TimeSpan.FromSeconds(4), before + TimeSpan.FromSeconds(5) + TimeSpan.FromSeconds(10));

        await DrainQuotationEventsAsync(failing);

        Assert.Equal(1L, await CountAsync(connectionString, pending, ("id", messageId)));

        Assert.Equal(1, await ExecuteAsync(connectionString,
            "UPDATE pipeline.inbox_messages SET claimed_until = now() - interval '1 second' WHERE message_id = @id",
            ("id", messageId)));
        await DrainQuotationEventsAsync(failing);

        Assert.Equal(1L, await CountAsync(connectionString, "SELECT count(*) FROM pipeline.deals WHERE customer_id = @c", ("c", customerId)));
        Assert.Equal(1L, await CountAsync(connectionString,
            "SELECT count(*) FROM pipeline.inbox_messages WHERE message_id = @id AND processed_at IS NOT NULL AND attempts = 2",
            ("id", messageId)));
    }

    private sealed class FirstSaveFailure
    {
        private int saves;

        public void ThrowOnFirstSave()
        {
            if (Interlocked.Increment(ref saves) == 1)
            {
                throw new InvalidOperationException("The first save of the message fails.");
            }
        }
    }

    private sealed class FailingUnitOfWork(IPipelineUnitOfWork inner, FirstSaveFailure failure) : IPipelineUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken cancellationToken)
        {
            failure.ThrowOnFirstSave();
            return inner.SaveChangesAsync(cancellationToken);
        }

        public void DiscardChanges() => inner.DiscardChanges();
    }
}
