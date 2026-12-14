using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Los avisos de las solicitudes tal como Payroll los escribe en <c>platform.outbox_messages</c> (spec 2026-12-14): se leen del
/// outbox después de llamar a la API real. La empleada es miembro con rol <c>admin</c>, que da <c>payroll.request.manage</c>, así que
/// también es aprobadora: crear no le avisa a ella porque es quien crea. El reloj queda el 2026-12-13 (domingo, 10:00 en Bogotá); la
/// empleada descansa sábado y domingo.
/// </summary>
public sealed class PayrollLeaveNoticesApiTests : IClassFixture<PayrollApiFixture>
{
    private const string SubmittedEvent = "payroll.leave-request.submitted.v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly PayrollApiFixture _fixture;

    public PayrollLeaveNoticesApiTests(PayrollApiFixture fixture) => _fixture = fixture;

    private Task<LeaveScene> NewSceneAsync() => NewLeaveSceneAsync(_fixture);

    private sealed record Notice(string CorrelationId, string Payload, DateTimeOffset OccurredAt)
    {
        public JsonElement Root => JsonDocument.Parse(Payload).RootElement;

        public Guid SubjectId => Root.GetProperty("subjectId").GetGuid();
    }

    private async Task<List<Notice>> NoticesAsync(LeaveScene scene, string eventName)
    {
        var connectionString = _fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT correlation_id, payload::text, occurred_at FROM platform.outbox_messages
            WHERE event_name = @event AND payload->>'tenantId' = @tenant ORDER BY occurred_at, correlation_id
            """,
            connection);
        command.Parameters.AddWithValue("event", eventName);
        command.Parameters.AddWithValue("tenant", scene.Tenant.Id.ToString());
        var rows = new List<Notice>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new Notice(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<DateTimeOffset>(2)));
        }

        return rows;
    }

    // Un miembro con rol `admin` (da payroll.request.manage) y el usuario con el que llega su aviso.
    private async Task<Guid> SeedApproverAsync(LeaveScene scene, string alias, string name) =>
        Guid.Parse((await SeedEmployeeMemberAsync(_fixture, scene.Tenant, alias, name)).SubjectId);

    private static async Task<Guid> RequestIdOfAsync(HttpResponseMessage response, string startDate)
    {
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var mine = await JsonOfAsync(response);
        return mine.GetProperty("requests").EnumerateArray()
            .Single(item => item.GetProperty("startDate").GetString() == startDate)
            .GetProperty("id").GetGuid();
    }

    private static async Task<Guid> RequestVacationAsync(LeaveScene scene, string startDate, string endDate) =>
        await RequestIdOfAsync(
            await scene.Employee.PostAsJsonAsync(scene.Url, new { type = "Vacation", startDate, endDate }, Ct), startDate);

    private static readonly string[] SubmittedKeys =
        ["employeeId", "employeeName", "endDate", "occurredAt", "requestId", "startDate", "subjectId", "tenantId"];

    private static IEnumerable<string> KeysOf(Notice notice) =>
        notice.Root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);

    [Fact]
    public async Task CreatingARequestNoticesEachApproverButTheCreator()
    {
        using var scene = await NewSceneAsync();
        var first = await SeedApproverAsync(scene, "admin1", "Admin Uno");
        var second = await SeedApproverAsync(scene, "admin2", "Admin Dos");
        await SeedMemberAsync(
            _fixture.Factory, $"quitado-{scene.Tenant.IdText[^12..]}@example.com", "Admin Quitado", "admin", removed: true,
            tenantId: scene.Tenant.IdText);
        await SeedMemberAsync(
            _fixture.Factory, $"asesor-{scene.Tenant.IdText[^12..]}@example.com", "Asesor", "advisor", tenantId: scene.Tenant.IdText);

        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");

        var notices = await NoticesAsync(scene, SubmittedEvent);
        Assert.Equal(new[] { first, second }.Order(), notices.Select(notice => notice.SubjectId).Order());
        foreach (var notice in notices)
        {
            var root = notice.Root;
            Assert.Equal(scene.Tenant.Id, root.GetProperty("tenantId").GetGuid());
            Assert.Equal(requestId, root.GetProperty("requestId").GetGuid());
            Assert.Equal(scene.EmployeeId, root.GetProperty("employeeId").GetGuid());
            Assert.Equal("Ana Pérez", root.GetProperty("employeeName").GetString());
            Assert.Equal("2026-12-14", root.GetProperty("startDate").GetString());
            Assert.Equal("2026-12-18", root.GetProperty("endDate").GetString());
            Assert.Equal(ThirteenthOfDecember, root.GetProperty("occurredAt").GetDateTimeOffset());
            Assert.Equal(ThirteenthOfDecember, notice.OccurredAt);
            Assert.Equal(SubmittedKeys, KeysOf(notice));
            Assert.Equal($"{requestId:N}:{notice.SubjectId:N}", notice.CorrelationId);
        }
    }

    [Fact]
    public async Task CreatingAnAbsenceNoticesWithoutTypeNotesOrFile()
    {
        using var scene = await NewSceneAsync();
        await SeedApproverAsync(scene, "admin1", "Admin Uno");
        var fileId = _fixture.Attachments.Seed(
            scene.Tenant.Id, scene.EmployeeId, ThirteenthOfDecember, "soporte-clinica-cardiologia.pdf",
            LeaveAttachmentState.Available);
        const string notes = "Cirugía de rodilla programada";

        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url,
            new { type = "GeneralIllness", startDate = "2026-12-14", endDate = "2026-12-16", fileId, isExtension = false, notes },
            Ct);

        await RequestIdOfAsync(response, "2026-12-14");
        var notice = Assert.Single(await NoticesAsync(scene, SubmittedEvent));
        Assert.Equal(SubmittedKeys, KeysOf(notice));
        foreach (var forbidden in new[] { "GeneralIllness", notes, fileId.ToString(), "soporte-clinica-cardiologia.pdf" })
        {
            Assert.DoesNotContain(forbidden, notice.Payload, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ACreationThatFailsWritesNoNotice()
    {
        using var scene = await NewSceneAsync();
        await SeedApproverAsync(scene, "admin1", "Admin Uno");

        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "Vacation", startDate = "2026-12-18", endDate = "2026-12-14" }, Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty(await NoticesAsync(scene, SubmittedEvent));
    }
}
