using System.Text.Json;
using Modules.Notifications.Domain;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>
/// Tarjeta 806: la campana del responsable cuando el plazo de soporte de su proyecto está por vencer. <c>projects.support.ending.v1</c> se arma
/// como lo escribe Projects y lo drena el consumidor real. La llave es el cierre, nunca el mensaje, el proyecto ni la fecha: el mismo cierre en
/// otro mensaje no agrega nada y volver a cerrar, aun con la misma fecha, sí.
/// </summary>
public sealed class InAppProjectSupportTests
{
    private const string Consumer = "notifications.in-app.projects";
    private const string SupportEvent = "projects.support.ending.v1";

    [Fact]
    public async Task TheResponsibleGetsOneEntryPerClosing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        await SeedRoleAsync(connectionString, tenantId, "proyectos", "projects.read");
        var (responsible, _) = await SeedMemberAsync(connectionString, tenantId, "Rita Responsable");
        await SetMembershipAsync(connectionString, responsible, "proyectos", "Active");
        await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var projectId = Guid.CreateVersion7();
        var closingId = Guid.CreateVersion7();
        var first = SupportPayload(tenantId, projectId, responsible, closingId);

        var messageId = await InsertOutboxAsync(connectionString, SupportEvent, first);
        await DrainAsync(factory, Consumer);

        var entry = Assert.Single(await EntriesAsync(connectionString, tenantId));
        Assert.Equal(responsible, entry.MemberId);
        Assert.Equal(nameof(InAppNotificationKind.ProjectSupportEnding), entry.Kind);
        Assert.Equal(projectId, entry.ResourceId);
        Assert.Equal($"project-support-ending:{closingId:D}", entry.DedupeKey);
        Assert.Equal(messageId, entry.SourceMessageId);
        Assert.Equal(["endsOn", "projectId", "projectName"], KeysOf(entry.Data));
        Assert.Equal(projectId, entry.Data.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", entry.Data.GetProperty("projectName").GetString());
        Assert.Equal("2027-01-02", entry.Data.GetProperty("endsOn").GetString());

        var again = await InsertOutboxAsync(connectionString, SupportEvent, first);
        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, again))!.ProcessedAt);
        Assert.Single(await EntriesAsync(connectionString, tenantId));

        var secondClosing = Guid.CreateVersion7();
        await InsertOutboxAsync(connectionString, SupportEvent, SupportPayload(tenantId, projectId, responsible, secondClosing));
        await DrainAsync(factory, Consumer);

        Assert.Equal(
            new[] { $"project-support-ending:{closingId:D}", $"project-support-ending:{secondClosing:D}" }.Order(StringComparer.Ordinal),
            (await EntriesAsync(connectionString, tenantId)).Select(row => row.DedupeKey).Order(StringComparer.Ordinal));
        Assert.All(publisher.Published, notice => Assert.Equal(responsible, notice.MemberId));
        Assert.Equal(2, publisher.Published.Count);
    }

    // Sin membresía activa o sin projects.read no hay aviso y nadie toma su lugar (regla 815), tampoco el dueño de la empresa.
    [Fact]
    public async Task AResponsibleWhoCannotReadProjectsGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var (otherTenantId, otherOwnerUserId, _) = await RegisterProjectsOwnerAsync(factory, connectionString);
        var otherOwner = await MemberIdOfAsync(connectionString, otherTenantId, otherOwnerUserId);
        await SeedRoleAsync(connectionString, tenantId, "proyectos", "projects.read");
        var (advisor, _) = await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var (suspended, _) = await SeedMemberAsync(connectionString, tenantId, "Suspendido");
        await SetMembershipAsync(connectionString, suspended, "proyectos", "Suspended");
        var (removed, _) = await SeedMemberAsync(connectionString, tenantId, "Retirado");
        await SetMembershipAsync(connectionString, removed, "proyectos", "Removed");
        var messageIds = new List<Guid>();
        foreach (var responsible in new[] { advisor, suspended, removed, Guid.CreateVersion7(), otherOwner })
        {
            messageIds.Add(await InsertOutboxAsync(
                connectionString, SupportEvent, SupportPayload(tenantId, Guid.CreateVersion7(), responsible, Guid.CreateVersion7())));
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

    private static string SupportPayload(Guid tenantId, Guid projectId, Guid responsibleMemberId, Guid closingId) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            projectId,
            projectName = "Portal de pacientes",
            responsibleMemberId,
            closingId,
            endsOn = "2027-01-02",
            occurredAt = DateTimeOffset.UtcNow,
        });
}
