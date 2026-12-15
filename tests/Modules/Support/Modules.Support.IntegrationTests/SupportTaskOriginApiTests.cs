using System.Net;
using System.Text;
using System.Text.Json;
using Modules.Support.Domain;
using Qep.Testing;
using static Modules.Support.IntegrationTests.SupportApiHarness;

namespace Modules.Support.IntegrationTests;

/// <summary>
/// Spec 2026-12-15 §2 (CA-1, lado de Soporte): una tarea con origen lo muestra en su detalle y en la bandeja de tareas, y un ticket de
/// cliente trae <c>origin: null</c> (presente, no omitido). <c>POST /support/tasks</c> no acepta origen: sólo nace por el contrato de
/// servicio, así que nadie puede apuntar una tarea a una cotización ajena. Host compartido, un tenant por prueba.
/// </summary>
public sealed class SupportTaskOriginApiTests(SharedSupportHost host) : IClassFixture<SharedSupportHost>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid QuotationId = Guid.Parse("0193a000-0000-7000-8000-0000000000b1");

    [Fact]
    public async Task TheTaskDetailAndTheInboxCarryTheOrigin()
    {
        var factory = await host.StartTestAsync();
        var manager = await SupportTicketScenario.StartAsync(factory);
        var assignee = await SeedMemberAsync(
            factory, "tomas.rueda@example.com", "Tomás Rueda", "advisor", tenantId: manager.Tenant);
        var customerTicket = SupportTicketScenario.Id(await manager.CreateAsync());
        var task = (await SupportTicketSeed.SaveInternalTicketAsync(
            factory, manager.TenantId, manager.CallerMemberId, assignee,
            origin: SupportTaskOrigin.Create(SupportTaskOriginKind.ProjectQuotation, QuotationId, "QUO-0001 · Portal de pacientes"))).Id.Value;

        using var detailRequest = new HttpRequestMessage(HttpMethod.Get, $"{manager.Url}/tickets/{task}");
        using var detail = await manager.Client.SendAsync(detailRequest, Ct);
        await ApiEvidence.WriteAsync("support_task_detail_with_origin.json", detailRequest, null, detail);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var origin = (await JsonAsync(detail)).GetProperty("origin");
        Assert.Equal("ProjectQuotation", origin.GetProperty("kind").GetString());
        Assert.Equal(QuotationId, origin.GetProperty("id").GetGuid());
        Assert.Equal("QUO-0001 · Portal de pacientes", origin.GetProperty("label").GetString());

        using var inboxRequest = new HttpRequestMessage(HttpMethod.Get, $"{manager.Url}/tickets?kind=internal");
        using var inbox = await manager.Client.SendAsync(inboxRequest, Ct);
        await ApiEvidence.WriteAsync("support_task_inbox_with_origin.json", inboxRequest, null, inbox);
        Assert.Equal(HttpStatusCode.OK, inbox.StatusCode);
        var row = (await JsonAsync(inbox)).GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("id").GetGuid() == task);
        Assert.Equal("ProjectQuotation", row.GetProperty("origin").GetProperty("kind").GetString());
        Assert.Equal(QuotationId, row.GetProperty("origin").GetProperty("id").GetGuid());
        Assert.Equal("QUO-0001 · Portal de pacientes", row.GetProperty("origin").GetProperty("label").GetString());

        var customerDetail = await manager.DetailAsync(customerTicket);
        Assert.Equal(JsonValueKind.Null, customerDetail.GetProperty("origin").ValueKind);
    }

    [Fact]
    public async Task CreatingATaskIgnoresAnOriginInTheBody()
    {
        var factory = await host.StartTestAsync();
        var manager = await SupportTicketScenario.StartAsync(factory);
        var assignee = await SeedMemberAsync(
            factory, "camila.ortiz@example.com", "Camila Ortiz", "advisor", tenantId: manager.Tenant);
        var json = $$"""
            {
              "subject": "Revisar la documentación de la API de agendas",
              "description": "Revisar la documentación antes de la reunión.",
              "assigneeMemberId": "{{assignee}}",
              "origin": { "kind": "ProjectQuotation", "id": "{{QuotationId}}", "label": "QUO-0001 · Portal de pacientes" }
            }
            """;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{manager.Url}/tasks")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        using var response = await manager.Client.SendAsync(request, Ct);

        await ApiEvidence.WriteAsync("support_task_created_without_origin.json", request, JsonDocument.Parse(json).RootElement, response);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var created = await JsonAsync(response);
        Assert.Equal(JsonValueKind.Null, created.GetProperty("origin").ValueKind);
        var stored = await manager.DetailAsync(created.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("origin").ValueKind);
    }
}
