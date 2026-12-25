using System.Text.Json;
using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Qep.Testing;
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
        await SeedRoleAsync(connectionString, tenantId, "proyectos", "projects.read");
        var (responsible, _) = await SeedMemberAsync(connectionString, tenantId, "Rita Responsable");
        await SetMembershipAsync(connectionString, responsible, "proyectos", "Active");
        await SeedMemberAsync(connectionString, tenantId, "Asesora");
        var projectId = Guid.CreateVersion7();

        string Payload(string status, int loggedMinutes, int notice) =>
            HoursPayload(tenantId, projectId, responsible, status, loggedMinutes, notice);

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

    // Tarjeta 812: el aviso trae el nombre del proyecto y sus horas, así que sólo le llega a un responsable activo que puede leer proyectos
    // (projects.read). No se busca un reemplazo: ni siquiera el dueño de la empresa, que sí tiene el permiso, recibe el de otro.
    [Fact]
    public async Task AResponsibleWhoCannotReadProjectsGetsNothing()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        using var factory = NewFactory(connectionString, publisher);
        var (tenantId, _, _) = await RegisterOwnerAsync(factory);
        var (otherTenantId, otherOwnerUserId, _) = await RegisterOwnerAsync(factory);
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
                connectionString, HoursEvent, HoursPayload(tenantId, Guid.CreateVersion7(), responsible, "AtRisk", 1440, 1)));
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

    /// <summary>The real adapter behind a switch: while <see cref="Fails"/> is on, reading the permission throws (the provoked failure);
    /// otherwise it delegates to the real <c>ProjectHoursNoticeRecipients</c>, so the retry is not a double.</summary>
    private sealed class PermissionFailure
    {
        public volatile bool Fails;
    }

    private sealed class SwitchableRecipients(IProjectHoursNoticeRecipients real, PermissionFailure failure) : IProjectHoursNoticeRecipients
    {
        public Task<bool> CanReceiveAsync(Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            failure.Fails
                ? throw new InvalidOperationException("The permissions are down.")
                : real.CanReceiveAsync(tenantId, memberId, cancellationToken);
    }

    // Una lectura fallida del permiso no se toma como «no puede»: el mensaje queda sin procesar y se reintenta al vencer su plazo.
    [Fact]
    public async Task IfThePermissionCannotBeReadTheMessageIsRetriedAndNothingIsLost()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var publisher = new RecordingMemberPublisher();
        var failure = new PermissionFailure { Fails = true };
        using var factory = new NotificationsApiFactory(
            connectionString,
            configureServices: services =>
            {
                services.RemoveAll<IRealtimeMemberPublisher>();
                services.AddSingleton<IRealtimeMemberPublisher>(publisher);
                TenantDeletionTestSupport.RemoveTenantDeletionWorker(services);
                var real = services.Single(descriptor => descriptor.ServiceType == typeof(IProjectHoursNoticeRecipients));
                services.Remove(real);
                services.AddSingleton(failure);
                services.AddScoped<IProjectHoursNoticeRecipients>(provider => new SwitchableRecipients(
                    (IProjectHoursNoticeRecipients)ActivatorUtilities.CreateInstance(provider, real.ImplementationType!), failure));
            });
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(connectionString, tenantId, ownerUserId);
        var messageId = await InsertOutboxAsync(
            connectionString, HoursEvent, HoursPayload(tenantId, Guid.CreateVersion7(), owner, "AtRisk", 1440, 1));

        await DrainAsync(factory, Consumer);

        var failed = await FindInboxAsync(connectionString, Consumer, messageId);
        Assert.Null(failed!.ProcessedAt);
        Assert.Empty(await EntriesAsync(connectionString, tenantId));
        Assert.Empty(publisher.Published);

        // The lease expires and the read is healthy again.
        failure.Fails = false;
        await PutInboxAsync(connectionString, Consumer, messageId, processedAt: null, DateTimeOffset.UtcNow.AddMinutes(-1), failed.Attempts);
        await DrainAsync(factory, Consumer);

        Assert.NotNull((await FindInboxAsync(connectionString, Consumer, messageId))!.ProcessedAt);
        Assert.Equal(owner, Assert.Single(await EntriesAsync(connectionString, tenantId)).MemberId);
        Assert.Single(publisher.Published);
    }

    private static string HoursPayload(
        Guid tenantId, Guid projectId, Guid responsibleMemberId, string status, int loggedMinutes, int notice) =>
        JsonSerializer.Serialize(new
        {
            tenantId,
            projectId,
            projectName = "Portal de pacientes",
            responsibleMemberId,
            status,
            loggedMinutes,
            estimatedMinutes = 1920,
            notice,
            occurredAt = DateTimeOffset.UtcNow,
        });
}
