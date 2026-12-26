using System.Text.Json;
using Modules.Quotations.Infrastructure.Persistence;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// El contrato de los dos eventos del seguimiento (spec 796) que lee la campana de Notifications: nombres y claves literales, con
/// el publicador real, sin token ni hash.
/// </summary>
public sealed class ProjectQuotationFollowUpEventsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheFollowUpEventsCarryTheirContract()
    {
        using var context = new QuotationsDbContextFactory().CreateDbContext([]);
        var publisher = new QuotationLifecycleEventPublisher(context);
        var quotation = ProjectClientResponseTests.Sent();
        var linkId = Guid.CreateVersion7();
        var sentAt = quotation.SentAt!.Value;

        publisher.PublishProjectAwaitingReply(quotation, linkId, sentAt, Now);
        publisher.PublishProjectExpiring(quotation, linkId, Now);

        var messages = context.Outbox.Local.ToDictionary(message => message.EventName, message => message.PayloadJson);
        Assert.Equal(2, messages.Count);
        var awaiting = Payload(messages["quotations.project-quotation.awaiting-reply.v1"]);
        var expiring = Payload(messages["quotations.project-quotation.expiring.v1"]);
        Assert.Equal(
            ["tenantId", "quotationId", "quotationNumber", "name", "leadMemberId", "linkId", "sentAt", "occurredAt"],
            awaiting.EnumerateObject().Select(property => property.Name));
        Assert.Equal(
            ["tenantId", "quotationId", "quotationNumber", "name", "leadMemberId", "linkId", "validUntil", "occurredAt"],
            expiring.EnumerateObject().Select(property => property.Name));
        foreach (var payload in new[] { awaiting, expiring })
        {
            Assert.Equal(quotation.TenantId, payload.GetProperty("tenantId").GetGuid());
            Assert.Equal(quotation.Id.Value, payload.GetProperty("quotationId").GetGuid());
            Assert.Equal(quotation.QuotationNumber, payload.GetProperty("quotationNumber").GetString());
            Assert.Equal(quotation.ProjectName, payload.GetProperty("name").GetString());
            Assert.Equal(quotation.AdvisorId.Value, payload.GetProperty("leadMemberId").GetGuid());
            Assert.Equal(linkId, payload.GetProperty("linkId").GetGuid());
            Assert.Equal(Now, payload.GetProperty("occurredAt").GetDateTimeOffset());
        }

        Assert.Equal(sentAt, awaiting.GetProperty("sentAt").GetDateTimeOffset());
        Assert.Equal("2027-01-15", expiring.GetProperty("validUntil").GetString());
        Assert.All(messages.Values, json =>
        {
            Assert.DoesNotContain("token", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("hash", json, StringComparison.OrdinalIgnoreCase);
        });
    }

    private static JsonElement Payload(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
