using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Notifications.Application;
using Modules.Notifications.Infrastructure.Messaging;
using Qep.Testing;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Lo que cada uno de los seis workers hace hoy, fijado antes de pasarlos a OutboxDeliveryWorker
/// (spec 2026-09-13, A6): su evento, su plantilla, un solo correo por mensaje y los dos caminos que
/// terminan en Failed sin enviar. Corre con los workers hospedados de verdad, así que no depende de
/// ninguna costura interna y vale igual antes y después del refactor.
/// </summary>
public sealed class DeliveryWorkersCharacterizationTests
{
    public static TheoryData<string, string> Events => new()
    {
        { "tenancy.membership-invited.v1", InvitationEmailTemplate.TemplateRef },
        { "customers.export-ready.v1", CustomerExportEmailTemplate.TemplateRef },
        { "catalog.product-export-ready.v1", ProductExportEmailTemplate.TemplateRef },
        { "quotations.export-ready.v1", QuotationsExportReadyEmailTemplate.TemplateRef },
        { "quotations.export-failed.v1", QuotationsExportFailedEmailTemplate.TemplateRef },
        { "suppliers.export-ready.v1", SupplierExportEmailTemplate.TemplateRef },
        { "wms.export-ready.v1", WmsExportEmailTemplate.TemplateRef },
        { "payroll.leave-request.submitted.v1", PayrollLeaveRequestSubmittedEmailTemplate.TemplateRef },
        { "payroll.leave-request.reviewed.v1", PayrollLeaveRequestReviewedEmailTemplate.TemplateRef },
    };

    [Theory]
    [MemberData(nameof(Events))]
    public async Task EachWorkerDeliversItsEventOnceToItsRecipient(string eventName, string templateRef)
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, runDeliveryWorkers: true);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);

        await InsertOutboxAsync(database.GetConnectionString(), eventName, PayloadFor(eventName, tenantId, ownerUserId));

        Assert.Equal(
            new NotificationRow("Sent", email, null),
            await WaitForNotificationAsync(database.GetConnectionString(), ownerUserId, templateRef));
        // Idempotente: los ticks siguientes no vuelven a mandar el mismo mensaje.
        await Task.Delay(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Single(await NotificationsForAsync(database.GetConnectionString(), ownerUserId, templateRef));
        Assert.Single(channel.Sent, message => message.ToAddress == email);
    }

    // D-R2: la fecha y el conteo del correo salen del formato del tenant. register-tenant lo deja en
    // yyyy-MM-dd y America/Bogota; el formato numérico se cambia aparte, a punto decimal.
    [Theory]
    [InlineData("customers.export-ready.v1", CustomerExportEmailTemplate.TemplateRef)]
    [InlineData("catalog.product-export-ready.v1", ProductExportEmailTemplate.TemplateRef)]
    [InlineData("quotations.export-ready.v1", QuotationsExportReadyEmailTemplate.TemplateRef)]
    [InlineData("suppliers.export-ready.v1", SupplierExportEmailTemplate.TemplateRef)]
    [InlineData("wms.export-ready.v1", WmsExportEmailTemplate.TemplateRef)]
    public async Task EachExportEmailUsesTheTenantRegionalFormat(string eventName, string templateRef)
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, runDeliveryWorkers: true);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        await SetTenantNumberFormatAsync(database.GetConnectionString(), tenantId, "1,234.56");

        await InsertOutboxAsync(
            database.GetConnectionString(),
            eventName,
            PayloadFor(eventName, tenantId, ownerUserId, count: 1234, expiresAt: new DateTimeOffset(2030, 1, 15, 15, 30, 0, TimeSpan.Zero)));

        var row = await WaitForNotificationAsync(
            database.GetConnectionString(), ownerUserId, templateRef);
        Assert.Equal(new NotificationRow("Sent", email, null), row);
        var message = Assert.Single(channel.Sent, sent => sent.ToAddress == email);
        Assert.Contains("2030-01-15 10:30", message.TextBody, StringComparison.Ordinal);
        Assert.Contains("1,234 ", message.TextBody, StringComparison.Ordinal);
    }

    // Spec 2026-12-12: el correo lleva el enlace a la pantalla de la SPA (que pide download-url con la sesión), nunca una URL prefirmada.
    [Theory]
    [InlineData("customers.export-ready.v1", CustomerExportEmailTemplate.TemplateRef)]
    [InlineData("catalog.product-export-ready.v1", ProductExportEmailTemplate.TemplateRef)]
    [InlineData("quotations.export-ready.v1", QuotationsExportReadyEmailTemplate.TemplateRef)]
    [InlineData("suppliers.export-ready.v1", SupplierExportEmailTemplate.TemplateRef)]
    [InlineData("wms.export-ready.v1", WmsExportEmailTemplate.TemplateRef)]
    public async Task EachExportEmailLinksToTheAppAndNotToTheBucket(string eventName, string templateRef)
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(),
            channel,
            runDeliveryWorkers: true,
            settings: new Dictionary<string, string> { ["Notifications:AppBaseUrl"] = "https://qep.example" });
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        var fileId = Guid.CreateVersion7();
        await InsertOutboxAsync(
            database.GetConnectionString(), eventName, PayloadFor(eventName, tenantId, ownerUserId, fileId: fileId));

        Assert.Equal(
            new NotificationRow("Sent", email, null),
            await WaitForNotificationAsync(database.GetConnectionString(), ownerUserId, templateRef));

        var message = Assert.Single(channel.Sent, sent => sent.ToAddress == email);
        Assert.Contains($"https://qep.example/exports/{fileId:D}?tenantId={tenantId:D}", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Amz-", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("X-Amz-", message.HtmlBody, StringComparison.Ordinal);
    }

    // Los mensajes de cotizaciones y pedidos que ya estaban en el outbox al desplegar traen la URL prefirmada y ningún fileId: se entregan como antes.
    [Fact]
    public async Task ALegacyQuotationsExportMessageStillSendsItsPresignedLink()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, runDeliveryWorkers: true);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(),
            "quotations.export-ready.v1",
            JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId = ownerUserId,
                kind = "Quotations",
                downloadUrl = "https://r2.test/exports/cotizaciones.xlsx?X-Amz-Signature=abc",
                fileName = "cotizaciones.xlsx",
                rowCount = 3,
                expiresAt = DateTimeOffset.UtcNow.AddHours(24),
            }));

        Assert.Equal(
            new NotificationRow("Sent", email, null),
            await WaitForNotificationAsync(database.GetConnectionString(), ownerUserId, QuotationsExportReadyEmailTemplate.TemplateRef));

        var message = Assert.Single(channel.Sent, sent => sent.ToAddress == email);
        Assert.Contains("https://r2.test/exports/cotizaciones.xlsx?X-Amz-Signature=abc", message.TextBody, StringComparison.Ordinal);
    }

    // Los mensajes que ya estaban en el outbox al desplegar traen la URL prefirmada y ningún fileId: se entregan como antes.
    [Fact]
    public async Task ALegacyCustomerExportMessageStillSendsItsPresignedLink()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, runDeliveryWorkers: true);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        await InsertOutboxAsync(
            database.GetConnectionString(),
            "customers.export-ready.v1",
            JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId = ownerUserId,
                downloadUrl = "https://r2.test/exports/clientes.xlsx?X-Amz-Signature=abc",
                fileName = "clientes.xlsx",
                customerCount = 3,
                expiresAt = DateTimeOffset.UtcNow.AddHours(24),
            }));

        Assert.Equal(
            new NotificationRow("Sent", email, null),
            await WaitForNotificationAsync(database.GetConnectionString(), ownerUserId, CustomerExportEmailTemplate.TemplateRef));

        var message = Assert.Single(channel.Sent, sent => sent.ToAddress == email);
        Assert.Contains("https://r2.test/exports/clientes.xlsx?X-Amz-Signature=abc", message.TextBody, StringComparison.Ordinal);
    }

    // Un evento encolado antes del token de invitación no tiene link que armar.
    [Fact]
    public async Task AnInvitationWithoutTokenIsFailedWithoutSending()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, runDeliveryWorkers: true);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);

        await InsertOutboxAsync(
            database.GetConnectionString(),
            "tenancy.membership-invited.v1",
            JsonSerializer.Serialize(new { userId = ownerUserId, tenantId = new { value = tenantId } }));

        Assert.Equal(
            new NotificationRow("Failed", email, "invitation_token_unavailable"),
            await WaitForNotificationAsync(database.GetConnectionString(), ownerUserId, InvitationEmailTemplate.TemplateRef));
        Assert.DoesNotContain(channel.Sent, message => message.ToAddress == email);
    }

    [Fact]
    public async Task ARecipientWithoutEmailIsFailedWithoutSending()
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, runDeliveryWorkers: true);
        var unknownUserId = Guid.CreateVersion7();
        // Acá no hay ClaimAsync ni request HTTP previo (no se registra owner) que dispare el arranque
        // del host, y sin él las migraciones no corrieron: el INSERT crudo de abajo falla con "relation
        // does not exist". Mismo precedente que InboxClaimsTests.
        _ = factory.Services;

        await InsertOutboxAsync(
            database.GetConnectionString(),
            "customers.export-ready.v1",
            PayloadFor("customers.export-ready.v1", Guid.CreateVersion7(), unknownUserId));

        Assert.Equal(
            new NotificationRow("Failed", string.Empty, "recipient_email_unavailable"),
            await WaitForNotificationAsync(database.GetConnectionString(), unknownUserId, CustomerExportEmailTemplate.TemplateRef));
        Assert.Empty(channel.Sent);
    }

    // Spec 2026-12-09 §2.6 (Q8): un evento de una empresa con la eliminación pedida que seguía en el outbox se consume (inbox
    // marcado) sin correo y sin fila en notifications.notifications. La guarda es de la base, así que vale para cada worker con
    // empresa, también con el tenantId anidado de Tenancy. Los workers se drenan a mano (sin hospedar) para que la aserción de
    // «no se mandó» no dependa de esperar un tick.
    [Theory]
    [MemberData(nameof(Events))]
    public async Task AnEventOfATenantBeingDeletedSendsNoEmailAndRecordsNothing(string eventName, string templateRef)
    {
        await using var database = await StartDatabaseAsync();
        var channel = new RecordingEmailChannel();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(), channel, configureServices: TenantDeletionTestSupport.RemoveTenantDeletionWorker);
        var (tenantId, ownerUserId, email) = await RegisterOwnerAsync(factory);
        var message = await InsertOutboxAsync(
            database.GetConnectionString(), eventName, PayloadFor(eventName, tenantId, ownerUserId));
        await TenantDeletionTestSupport.RequestTenantDeletionAsync(factory.Services, tenantId);

        var workers = factory.Services.GetServices<OutboxDeliveryWorker>().ToList();
        foreach (var worker in workers)
        {
            await worker.DrainAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty(await NotificationsForAsync(database.GetConnectionString(), ownerUserId, templateRef));
        Assert.DoesNotContain(channel.Sent, sent => sent.ToAddress == email);
        var processed = new List<InboxRow>();
        foreach (var worker in workers)
        {
            if (await FindInboxAsync(database.GetConnectionString(), worker.ConsumerName, message) is { ProcessedAt: not null } row)
            {
                processed.Add(row);
            }
        }

        Assert.Single(processed);
    }

    // Los payloads tal como los escriben los productores: Tenancy anida el tenantId en "value".
    private static string PayloadFor(
        string eventName, Guid tenantId, Guid subjectId, int count = 3, DateTimeOffset? expiresAt = null, Guid? fileId = null) => eventName switch
        {
            "tenancy.membership-invited.v1" => JsonSerializer.Serialize(
                new { userId = subjectId, tenantId = new { value = tenantId }, token = "invitation-token" }),
            "customers.export-ready.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                fileId = fileId ?? Guid.CreateVersion7(),
                fileName = "clientes.xlsx",
                customerCount = count,
                expiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(24),
            }),
            "catalog.product-export-ready.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                fileId = fileId ?? Guid.CreateVersion7(),
                fileName = "productos.xlsx",
                productCount = count,
                expiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(24),
            }),
            "quotations.export-ready.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                kind = "Quotations",
                fileId = fileId ?? Guid.CreateVersion7(),
                fileName = "cotizaciones-2026-09-13-1530.xlsx",
                rowCount = count,
                expiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(24),
            }),
            "quotations.export-failed.v1" => JsonSerializer.Serialize(new { tenantId, subjectId, kind = "Orders" }),
            "suppliers.export-ready.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                fileId = fileId ?? Guid.CreateVersion7(),
                fileName = "proveedores.xlsx",
                supplierCount = count,
                expiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(24),
            }),
            "wms.export-ready.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                fileId = fileId ?? Guid.CreateVersion7(),
                fileName = "saldos.xlsx",
                rowCount = count,
                expiresAt = expiresAt ?? DateTimeOffset.UtcNow.AddHours(24),
            }),
            "payroll.leave-request.submitted.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                requestId = Guid.CreateVersion7(),
                employeeId = Guid.CreateVersion7(),
                employeeName = "Ana Pérez",
                startDate = "2027-01-04",
                endDate = "2027-01-08",
                occurredAt = DateTimeOffset.UtcNow,
            }),
            "payroll.leave-request.reviewed.v1" => JsonSerializer.Serialize(new
            {
                tenantId,
                subjectId,
                requestId = Guid.CreateVersion7(),
                outcome = "Rejected",
                startDate = "2027-01-04",
                endDate = "2027-01-08",
                rejectionReason = "No hay cupo",
                occurredAt = DateTimeOffset.UtcNow,
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(eventName), eventName, "No payload for this event."),
        };
}
