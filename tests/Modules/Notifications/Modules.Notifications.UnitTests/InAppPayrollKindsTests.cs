using System.Text.Json;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;

namespace Modules.Notifications.UnitTests;

/// <summary>Spec 2026-12-14 (avisos de solicitudes): the four leave request kinds always carry every key of the kind, <c>null</c> when absent,
/// and never anything the producer should not have sent (type, notes, file).</summary>
public sealed class InAppPayrollKindsTests
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    public static TheoryData<InAppNotificationKind, string[]> Kinds => new()
    {
        { InAppNotificationKind.PayrollLeaveRequestSubmitted, ["compensatedDays", "employeeId", "employeeName", "endDate", "requestId", "startDate"] },
        { InAppNotificationKind.PayrollLeaveRequestApproved, ["compensatedDays", "endDate", "requestId", "startDate"] },
        { InAppNotificationKind.PayrollLeaveRequestRejected, ["compensatedDays", "endDate", "rejectionReason", "requestId", "startDate"] },
        { InAppNotificationKind.PayrollLeaveRequestAnnulled, ["compensatedDays", "endDate", "requestId", "startDate"] },
    };

    private static async Task<JsonElement> DataOfAsync(InAppNotificationKind kind, string storedData)
    {
        var entry = InAppNotification.Create(Tenant, Guid.CreateVersion7(), kind, null, storedData, "k", null, DateTimeOffset.UtcNow);
        var dtos = await InAppNotificationMapper.ToDtosAsync(
            [entry], Tenant, new NoNames(), DateTimeOffset.UtcNow, TestContext.Current.CancellationToken);
        Assert.Equal(kind.ToString(), dtos[0].Kind);
        return dtos[0].Data;
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task MapperKeysAreAlwaysPresentNullWhenMissing(InAppNotificationKind kind, string[] keys)
    {
        var data = await DataOfAsync(kind, "{}");

        Assert.Equal(keys, data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.All(data.EnumerateObject(), property => Assert.Equal(JsonValueKind.Null, property.Value.ValueKind));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task MapperServesOnlyTheKeysOfTheKind(InAppNotificationKind kind, string[] keys)
    {
        var stored = JsonSerializer.Serialize(new
        {
            requestId = Guid.CreateVersion7(),
            employeeId = Guid.CreateVersion7(),
            employeeName = "Ana Pérez",
            startDate = "2027-01-04",
            endDate = "2027-01-08",
            rejectionReason = "Faltan días",
            type = "GeneralIllness",
            notes = "texto libre",
            fileId = Guid.CreateVersion7(),
            subjectId = Guid.CreateVersion7(),
        });

        var data = await DataOfAsync(kind, stored);

        Assert.Equal(keys, data.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal("2027-01-04", data.GetProperty("startDate").GetString());
        Assert.False(data.TryGetProperty("type", out _));
        Assert.False(data.TryGetProperty("notes", out _));
        Assert.False(data.TryGetProperty("fileId", out _));
        Assert.False(data.TryGetProperty("subjectId", out _));
    }

    [Fact]
    public void TheKindsFitTheStoredColumn() =>
        Assert.All(
            Enum.GetNames<InAppNotificationKind>().Where(name => name.StartsWith("PayrollLeaveRequest", StringComparison.Ordinal)),
            name => Assert.True(name.Length <= 64));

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
