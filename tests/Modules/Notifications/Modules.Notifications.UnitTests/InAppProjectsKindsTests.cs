using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-12-15: the bell of a project quotation scope sent to pricing serves exactly the four keys the consumer stores.</summary>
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

    private sealed class NoNames : IInAppNotificationNames
    {
        public Task<IReadOnlyDictionary<Guid, string>> MemberNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());

        public Task<IReadOnlyDictionary<Guid, string>> ConversationContactNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
