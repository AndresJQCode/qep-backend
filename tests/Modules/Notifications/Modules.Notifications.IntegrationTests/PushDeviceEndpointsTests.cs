using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.InApp;
using Npgsql;
using static Modules.Notifications.IntegrationTests.InAppTestSupport;
using static Modules.Notifications.IntegrationTests.NotificationsDeliveryHarness;

namespace Modules.Notifications.IntegrationTests;

/// <summary>Spec 2026-11-28 §4.5: registering the installations of the app that will receive push. Session only; 403, never 404.</summary>
public sealed class PushDeviceEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Route(Guid tenantId, Guid installationId) => $"/api/v1/tenants/{tenantId}/me/devices/{installationId}";

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid tenantId, Guid installationId, string token, string platform = "android") =>
        client.PutAsJsonAsync(Route(tenantId, installationId), new { platform, token }, Ct);

    private static async Task<List<DeviceRow>> DevicesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT installation_id, tenant_id, member_id, platform, token, registered_at, renewed_at FROM notifications.push_devices ORDER BY renewed_at, id",
            connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<DeviceRow>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new DeviceRow(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
                reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return rows;
    }

    private static async Task InsertDeviceAsync(
        string connectionString, Guid tenantId, Guid memberId, Guid installationId, string token, DateTimeOffset renewedAt)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO notifications.push_devices (id, tenant_id, member_id, installation_id, platform, token, registered_at, renewed_at)
            VALUES (@id, @tenant, @member, @installation, 'android', @token, @renewed, @renewed)
            """,
            connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("tenant", tenantId);
        command.Parameters.AddWithValue("member", memberId);
        command.Parameters.AddWithValue("installation", installationId);
        command.Parameters.AddWithValue("token", token);
        command.Parameters.AddWithValue("renewed", renewedAt);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task PutRegistersAndRenewsTheDevice()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        using var client = ClientFor(factory, tenantId, ownerUserId);
        var installation = Guid.NewGuid();

        var first = await PutAsync(client, tenantId, installation, "token-1");
        var firstRow = Assert.Single(await DevicesAsync(database.GetConnectionString()));
        await Task.Delay(20, Ct);
        var second = await PutAsync(client, tenantId, installation, "token-2");

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        var row = Assert.Single(await DevicesAsync(database.GetConnectionString()));
        Assert.Equal((installation, tenantId, owner, "android", "token-2"), (row.InstallationId, row.TenantId, row.MemberId, row.Platform, row.Token));
        Assert.Equal(firstRow.RegisteredAt, row.RegisteredAt);
        Assert.True(row.RenewedAt > firstRow.RenewedAt);
    }

    [Fact]
    public async Task PutUnderAnotherMemberMovesTheInstallation()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var other = await SeedMemberAsync(database.GetConnectionString(), tenantId, "Otra Persona");
        using var ownerClient = ClientFor(factory, tenantId, ownerUserId);
        using var otherClient = ClientFor(factory, tenantId, other.UserId);
        var installation = Guid.NewGuid();

        await PutAsync(ownerClient, tenantId, installation, "shared-token");
        var moved = await PutAsync(otherClient, tenantId, installation, "shared-token");

        Assert.Equal(HttpStatusCode.NoContent, moved.StatusCode);
        var row = Assert.Single(await DevicesAsync(database.GetConnectionString()));
        Assert.Equal(other.MemberId, row.MemberId);
    }

    [Fact]
    public async Task PutWithATokenOfAnotherInstallationReplacesIt()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        using var client = ClientFor(factory, tenantId, ownerUserId);
        var oldInstallation = Guid.NewGuid();
        var newInstallation = Guid.NewGuid();

        await PutAsync(client, tenantId, oldInstallation, "same-token");
        var response = await PutAsync(client, tenantId, newInstallation, "same-token");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var row = Assert.Single(await DevicesAsync(database.GetConnectionString()));
        Assert.Equal(newInstallation, row.InstallationId);
    }

    [Fact]
    public async Task DeleteRemovesOnlyTheCallersDevice()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        using var client = ClientFor(factory, tenantId, ownerUserId);
        var mine = Guid.NewGuid();
        var kept = Guid.NewGuid();
        await PutAsync(client, tenantId, mine, "token-mine");
        await PutAsync(client, tenantId, kept, "token-kept");

        var response = await client.DeleteAsync(Route(tenantId, mine), Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal([kept], (await DevicesAsync(database.GetConnectionString())).Select(row => row.InstallationId));
    }

    [Fact]
    public async Task DeleteOfAnotherMembersDeviceIsANoOp204()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var other = await SeedMemberAsync(database.GetConnectionString(), tenantId, "Otra Persona");
        using var ownerClient = ClientFor(factory, tenantId, ownerUserId);
        using var otherClient = ClientFor(factory, tenantId, other.UserId);
        var installation = Guid.NewGuid();
        await PutAsync(ownerClient, tenantId, installation, "token-owner");

        var foreign = await otherClient.DeleteAsync(Route(tenantId, installation), Ct);
        var missing = await otherClient.DeleteAsync(Route(tenantId, Guid.NewGuid()), Ct);

        Assert.Equal(HttpStatusCode.NoContent, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, missing.StatusCode);
        Assert.Single(await DevicesAsync(database.GetConnectionString()));
    }

    [Fact]
    public async Task PutWithForeignTenantIsForbidden()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        using var client = ClientFor(factory, tenantId, ownerUserId);
        var foreign = Guid.CreateVersion7();

        var put = await PutAsync(client, foreign, Guid.NewGuid(), "token");
        var delete = await client.DeleteAsync(Route(foreign, Guid.NewGuid()), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        var problem = await put.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("authorization.denied", problem.GetProperty("code").GetString());
        Assert.Empty(await DevicesAsync(database.GetConnectionString()));
    }

    [Theory]
    [InlineData("ios", "token", "platform")]
    [InlineData("android", "", "token")]
    public async Task PutRejectsAnUnknownPlatformWithValidationFailed(string platform, string token, string field)
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        using var client = ClientFor(factory, tenantId, ownerUserId);

        var response = await PutAsync(client, tenantId, Guid.NewGuid(), token, platform);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _));
        Assert.Empty(await DevicesAsync(database.GetConnectionString()));
    }

    [Fact]
    public async Task PutRejectsATokenOverTheLimit()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        using var client = ClientFor(factory, tenantId, ownerUserId);

        var response = await PutAsync(client, tenantId, Guid.NewGuid(), new string('a', PushDevice.TokenMaxLength + 1));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task NonGuidInstallationIdIs404()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        using var client = ClientFor(factory, tenantId, ownerUserId);

        var response = await client.PutAsJsonAsync($"/api/v1/tenants/{tenantId}/me/devices/not-a-guid", new { platform = "android", token = "t" }, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MemberOverTheDeviceCapDropsTheOldest()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = NewFactory(database.GetConnectionString(), new RecordingMemberPublisher());
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var now = DateTimeOffset.UtcNow;
        var installations = new List<Guid>();
        for (var index = 0; index < PushDevice.MaxPerMember; index++)
        {
            var installation = Guid.NewGuid();
            installations.Add(installation);
            await InsertDeviceAsync(database.GetConnectionString(), tenantId, owner, installation, $"token-{index}", now.AddHours(-(PushDevice.MaxPerMember - index)));
        }

        using var client = ClientFor(factory, tenantId, ownerUserId);
        var response = await PutAsync(client, tenantId, Guid.NewGuid(), "token-new");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var rows = await DevicesAsync(database.GetConnectionString());
        Assert.Equal(PushDevice.MaxPerMember, rows.Count);
        Assert.DoesNotContain(rows, row => row.InstallationId == installations[0]);
        Assert.Contains(rows, row => row.Token == "token-new");
    }

    [Fact]
    public async Task StaleDevicesArePurged()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new NotificationsApiFactory(
            database.GetConnectionString(),
            configureServices: services =>
            {
                foreach (var descriptor in services
                    .Where(item => item.ServiceType == typeof(IHostedService) && item.ImplementationType == typeof(InAppNotificationRetentionWorker))
                    .ToList())
                {
                    services.Remove(descriptor);
                }
            });
        var (tenantId, ownerUserId, _) = await RegisterOwnerAsync(factory);
        var owner = await MemberIdOfAsync(database.GetConnectionString(), tenantId, ownerUserId);
        var now = DateTimeOffset.UtcNow;
        var fresh = Guid.NewGuid();
        await InsertDeviceAsync(database.GetConnectionString(), tenantId, owner, Guid.NewGuid(), "stale", now.AddDays(-PushDevice.StaleAfterDays - 1));
        await InsertDeviceAsync(database.GetConnectionString(), tenantId, owner, fresh, "fresh", now.AddDays(-PushDevice.StaleAfterDays + 1));

        var deleted = await ActivatorUtilities.CreateInstance<InAppNotificationRetentionWorker>(factory.Services).PurgeStaleDevicesAsync(now, Ct);

        Assert.Equal(1, deleted);
        Assert.Equal([fresh], (await DevicesAsync(database.GetConnectionString())).Select(row => row.InstallationId));
    }

    private sealed record DeviceRow(
        Guid InstallationId, Guid TenantId, Guid MemberId, string Platform, string Token, DateTimeOffset RegisteredAt, DateTimeOffset RenewedAt);
}
