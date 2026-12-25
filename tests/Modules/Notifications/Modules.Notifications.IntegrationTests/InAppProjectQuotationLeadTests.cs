using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Tarjeta 815: los dos avisos al líder de una cotización de proyecto («Pasar a precio» y la respuesta del cliente) llevan su nombre y su
/// número, así que sólo le llegan a un líder activo que puede leerla (<c>projects.read</c>). Se drenan con el consumidor real y el adaptador
/// real de Bootstrapper. No se busca reemplazo.
/// </summary>
public sealed class InAppProjectQuotationLeadTests
{
    private const string Consumer = "notifications.in-app.projects";
    private const string SubmittedEvent = "quotations.project-quotation.scope-submitted.v1";
    private const string RespondedEvent = "quotations.project-quotation.client-responded.v1";

    [Fact]
    public async Task ALeadWhoCannotReadTheQuotationGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var (otherTenantId, otherOwnerUserId, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var otherOwner = await MemberIdOfAsync(connectionString, otherTenantId, otherOwnerUserId);
        await SeedRoleAsync(connectionString, tenantId, "lectura", "projects.read");
        await SeedRoleAsync(connectionString, tenantId, "trabajo", "projects.work");
        var (worker, _) = await SeedMemberAsync(connectionString, tenantId, "Trabajador");
        await SetMembershipAsync(connectionString, worker, "trabajo", "Active");
        var (suspended, _) = await SeedMemberAsync(connectionString, tenantId, "Suspendido");
        await SetMembershipAsync(connectionString, suspended, "lectura", "Suspended");
        var (removed, _) = await SeedMemberAsync(connectionString, tenantId, "Retirado");
        await SetMembershipAsync(connectionString, removed, "lectura", "Removed");
        var messageIds = new List<Guid>();
        foreach (var lead in new[] { worker, suspended, removed, Guid.CreateVersion7(), otherOwner })
        {
            messageIds.Add(await InsertOutboxAsync(connectionString, SubmittedEvent, SubmittedPayload(tenantId, lead)));
            messageIds.Add(await InsertOutboxAsync(connectionString, RespondedEvent, RespondedPayload(tenantId, lead)));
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

    [Fact]
    public async Task ALeadWhoseOwnRoleReadsProjectsGetsTheNotice()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        await SeedRoleAsync(connectionString, tenantId, "lectura", "projects.read");
        var (lead, _) = await SeedMemberAsync(connectionString, tenantId, "Lina Líder");
        await SetMembershipAsync(connectionString, lead, "lectura", "Active");
        await InsertOutboxAsync(connectionString, SubmittedEvent, SubmittedPayload(tenantId, lead));
        await InsertOutboxAsync(connectionString, RespondedEvent, RespondedPayload(tenantId, lead));

        await DrainAsync(factory, Consumer);

        var entries = await EntriesAsync(connectionString, tenantId);
        Assert.All(entries, entry => Assert.Equal(lead, entry.MemberId));
        Assert.Equal(
            [
                nameof(InAppNotificationKind.ProjectQuotationClientResponded),
                nameof(InAppNotificationKind.ProjectQuotationScopeSubmitted),
            ],
            entries.Select(entry => entry.Kind).Order(StringComparer.Ordinal));
        Assert.Equal(2, publisher.Published.Count);
    }

    // Una lectura fallida del permiso no se toma como «no puede»: el mensaje queda sin procesar y se reintenta al vencer su plazo.
    [Theory]
    [InlineData(SubmittedEvent)]
    [InlineData(RespondedEvent)]
    public Task IfThePermissionCannotBeReadTheNoticeIsRetried(string eventName) =>
        AssertRetriedUntilThePortRecoversAsync<IProjectHoursNoticeRecipients>(
            Consumer,
            eventName,
            (tenantId, owner) => eventName == SubmittedEvent ? SubmittedPayload(tenantId, owner) : RespondedPayload(tenantId, owner));

    private static string SubmittedPayload(Guid tenantId, Guid leadMemberId) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            quotationId = Guid.CreateVersion7(),
            quotationNumber = "QUO-2026-0001",
            name = "Portal de pacientes",
            leadMemberId,
            submittedByMemberId = Guid.CreateVersion7(),
            version = 3,
            occurredAt = DateTimeOffset.UtcNow,
        });

    private static string RespondedPayload(Guid tenantId, Guid leadMemberId) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            quotationId = Guid.CreateVersion7(),
            quotationNumber = "QUO-2026-0001",
            name = "Portal de pacientes",
            leadMemberId,
            answer = "ChangesRequested",
            version = 7,
            occurredAt = DateTimeOffset.UtcNow,
        });
}
