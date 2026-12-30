using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-12-15 and later: every bell entry of Projects serves exactly the keys of its kind, never more of what is stored.</summary>
public sealed class InAppProjectsKindsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    [Fact]
    public async Task MapperServesOnlyTheKeysOfTheKind()
    {
        var quotationId = Guid.CreateVersion7();
        var submittedBy = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new
        {
            name = "Bodega norte",
            quotationId,
            quotationNumber = "COT-100",
            submittedByMemberId = submittedBy,
            lineCosts = "secret",
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.ProjectQuotationScopeSubmitted, null, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal(
            ["name", "quotationId", "quotationNumber", "submittedByMemberId"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(quotationId, data.GetProperty("quotationId").GetGuid());
        Assert.False(data.TryGetProperty("lineCosts", out _));
    }

    [Fact]
    public async Task TimerRunningLongServesOnlyItsFourKeys()
    {
        var projectId = Guid.CreateVersion7();
        var storyId = Guid.CreateVersion7();
        var startedAt = new DateTimeOffset(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);
        var stored = JsonSerializer.Serialize(new
        {
            projectId,
            storyId,
            storyKey = "HU-7",
            startedAt,
            storyTitle = "secret",
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.ProjectTimerRunningLong, storyId, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal(
            ["projectId", "startedAt", "storyId", "storyKey"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("HU-7", data.GetProperty("storyKey").GetString());
        Assert.False(data.TryGetProperty("storyTitle", out _));
    }

    [Fact]
    public async Task MilestoneDueServesOnlyItsSixKeys()
    {
        var projectId = Guid.CreateVersion7();
        var milestoneId = Guid.CreateVersion7();
        var chargeId = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new
        {
            projectId,
            projectName = "Portal de pacientes",
            milestoneId,
            milestoneName = "Cierre",
            chargeId,
            dueOn = "2027-03-31",
            amount = 1500000,
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.ProjectMilestoneDue, chargeId, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal(
            ["chargeId", "dueOn", "milestoneId", "milestoneName", "projectId", "projectName"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("2027-03-31", data.GetProperty("dueOn").GetString());
        Assert.Equal("Cierre", data.GetProperty("milestoneName").GetString());
        Assert.False(data.TryGetProperty("amount", out _));
    }

    [Fact]
    public async Task CutReadyServesOnlyItsFourKeys()
    {
        var projectId = Guid.CreateVersion7();
        var chargeId = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new
        {
            projectId,
            projectName = "Portal de pacientes",
            chargeId,
            cutOn = "2027-02-28",
            amount = 1500000,
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.ProjectCutReady, chargeId, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal("ProjectCutReady", dtos[0].Kind);
        Assert.Equal(
            ["chargeId", "cutOn", "projectId", "projectName"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(chargeId, data.GetProperty("chargeId").GetGuid());
        Assert.Equal("2027-02-28", data.GetProperty("cutOn").GetString());
        Assert.Equal(projectId, data.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", data.GetProperty("projectName").GetString());
        Assert.False(data.TryGetProperty("amount", out _));
    }

    [Theory]
    [InlineData(InAppNotificationKind.ProjectHoursAtRisk)]
    [InlineData(InAppNotificationKind.ProjectHoursOver)]
    public async Task HoursNoticesServeOnlyTheirFourKeys(InAppNotificationKind kind)
    {
        var projectId = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new
        {
            projectId,
            projectName = "Portal de pacientes",
            loggedMinutes = 1440,
            estimatedMinutes = 1920,
            amount = 1500000,
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), kind, projectId, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal(
            ["estimatedMinutes", "loggedMinutes", "projectId", "projectName"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(projectId, data.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", data.GetProperty("projectName").GetString());
        Assert.Equal(1440, data.GetProperty("loggedMinutes").GetInt32());
        Assert.Equal(1920, data.GetProperty("estimatedMinutes").GetInt32());
        Assert.False(data.TryGetProperty("amount", out _));
    }

    [Fact]
    public async Task SupportEndingServesOnlyItsThreeKeys()
    {
        var projectId = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new
        {
            projectId,
            projectName = "Portal de pacientes",
            endsOn = "2027-01-02",
            amount = 1500000,
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.ProjectSupportEnding, projectId, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal("ProjectSupportEnding", dtos[0].Kind);
        Assert.Equal(
            ["endsOn", "projectId", "projectName"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(projectId, data.GetProperty("projectId").GetGuid());
        Assert.Equal("Portal de pacientes", data.GetProperty("projectName").GetString());
        Assert.Equal("2027-01-02", data.GetProperty("endsOn").GetString());
    }

    [Fact]
    public async Task ClientRespondedServesOnlyItsFourKeys()
    {
        var quotationId = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new
        {
            answer = "Rejected",
            name = "Portal de pacientes",
            quotationId,
            quotationNumber = "COT-100",
            comment = "secret",
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), InAppNotificationKind.ProjectQuotationClientResponded, quotationId, stored, "k", null,
            DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal("ProjectQuotationClientResponded", dtos[0].Kind);
        Assert.Equal(
            ["answer", "name", "quotationId", "quotationNumber"],
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Rejected", data.GetProperty("answer").GetString());
        Assert.Equal(quotationId, data.GetProperty("quotationId").GetGuid());
        Assert.False(data.TryGetProperty("comment", out _));
    }

    // Spec 796: los dos avisos de seguimiento. Cada uno sirve sus cuatro claves; lo demás que haya guardado no sale.
    [Theory]
    [InlineData(InAppNotificationKind.ProjectQuotationAwaitingReply, "sentAt", "2026-12-04T15:00:00+00:00")]
    [InlineData(InAppNotificationKind.ProjectQuotationExpiring, "validUntil", "2026-12-20")]
    public async Task TheFollowUpNoticesServeOnlyTheirKeys(InAppNotificationKind kind, string dateKey, string date)
    {
        var quotationId = Guid.CreateVersion7();
        var stored = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["name"] = "Portal de pacientes",
            ["quotationId"] = quotationId,
            ["quotationNumber"] = "COT-100",
            [dateKey] = date,
            ["linkId"] = Guid.CreateVersion7(),
        });
        var entry = InAppNotification.Create(
            Tenant, Guid.CreateVersion7(), kind, quotationId, stored, "k", null, DateTimeOffset.UtcNow);

        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        var data = dtos[0].Data;

        Assert.Equal(kind.ToString(), dtos[0].Kind);
        Assert.Equal(
            new[] { "name", "quotationId", "quotationNumber", dateKey }.Order(StringComparer.Ordinal),
            data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Portal de pacientes", data.GetProperty("name").GetString());
        Assert.Equal(quotationId, data.GetProperty("quotationId").GetGuid());
        Assert.Equal("COT-100", data.GetProperty("quotationNumber").GetString());
        Assert.Equal(date, data.GetProperty(dateKey).GetString());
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
