using System.Text.Json;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Tarjeta 790: la campana del responsable cuando las horas de su proyecto cruzan un umbral. <c>projects.hours.threshold-reached.v1</c> se arma
/// como lo escribe Projects y lo drena el consumidor real. La llave es el proyecto y el número del aviso, nunca el mensaje: el mismo cuerpo en
/// otro mensaje no agrega nada y un cruce nuevo sí.
/// </summary>
public sealed class InAppProjectHoursTests
{
    private const string Consumer = "notifications.in-app.projects";
    private const string HoursEvent = "projects.hours.threshold-reached.v1";

    [Fact]
    public async Task TheResponsibleGetsOneEntryPerNotice()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterOwnerAsync(factory);
        var (responsible, _) = await SeedMemberAsync(connectionString, tenantId, "Rita Responsable");
        await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var projectId = Guid.CreateVersion7();

        string Payload(string status, int loggedMinutes, int notice) => JsonSerializer.Serialize(new
        {
            tenantId,
            projectId,
            projectName = "Portal de pacientes",
            responsibleMemberId = responsible,
            status,
            loggedMinutes,
            estimatedMinutes = 1920,
            notice,
            occurredAt = DateTimeOffset.UtcNow,
        });

        var atRisk = Payload("AtRisk", 1440, 1);
        var messageId = await InsertOutboxAsync(connectionString, HoursEvent, atRisk);
        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(connectionString, tenantId));
        Assert.Equal(responsible, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.ProjectHoursAtRisk), entry.Kind);
        Assert.Equal(projectId, entry.ResourceId);
        Assert.Equal($"project-hours:{projectId:D}:1", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        Assert.Equal(["estimatedMinutes", "loggedMinutes", "projectId", "projectName"], KeysOf(entry.Data));
        Assert.Equal(projectId, entry.Data.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", entry.Data.GetProperty("projectName").GetString());
        Assert.Equal(1440, entry.Data.GetProperty("loggedMinutes").GetInt32());
        Assert.Equal(1920, entry.Data.GetProperty("estimatedMinutes").GetInt32());

        var again = await InsertOutboxAsync(connectionString, HoursEvent, atRisk);
        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, again))!.ProcessedAt);
        Assert.Single(await EntriesAsync(connectionString, tenantId));

        await InsertOutboxAsync(connectionString, HoursEvent, Payload("Over", 1921, 2));
        await InsertOutboxAsync(connectionString, HoursEvent, Payload("Over", 2401, 3));
        await DrainAsync(factory, Consumer);

        var over = (await EntriesAsync(connectionString, tenantId))
            .Where(row => row.Kind == nameof(InAppNotificationKind.ProjectHoursOver))
            .ToList();
        Assert.Equal(
            [$"project-hours:{projectId:D}:2", $"project-hours:{projectId:D}:3"],
            over.Select(row => row.DedupeKey).Order(StringComparer.Ordinal));
        Assert.All(over, row => Assert.Equal(responsible, row.MemberId));
        Assert.Equal(3, (await EntriesAsync(connectionString, tenantId)).Count);
        Assert.All(publisher.Published, notice => Assert.Equal(responsible, notice.MemberId));
        Assert.Equal(3, publisher.Published.Count);
    }
}
