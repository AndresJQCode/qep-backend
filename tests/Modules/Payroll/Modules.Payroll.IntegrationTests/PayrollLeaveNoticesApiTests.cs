using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Payroll.Application;
using Modules.Tenancy.Infrastructure.Persistence;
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
    private const string Manage = "payroll.request.manage";

    private const string SubmittedEvent = "payroll.leave-request.submitted.v1";

    private const string ReviewedEvent = "payroll.leave-request.reviewed.v1";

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
        ["compensatedDays", "employeeId", "employeeName", "endDate", "occurredAt", "requestId", "startDate", "subjectId", "tenantId"];

    private static IEnumerable<string> KeysOf(Notice notice) =>
        notice.Root.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal);

    private static readonly string[] ReviewedKeys =
        ["compensatedDays", "endDate", "occurredAt", "outcome", "rejectionReason", "requestId", "startDate", "subjectId", "tenantId"];

    // Quien llama como empleada: su usuario es el destinatario de lo que se le avisa.
    private static Guid EmployeeUserId(LeaveScene scene) =>
        Guid.Parse(scene.Employee.DefaultRequestHeaders.GetValues("X-Subject-Id").Single());

    private static string ReviewUrl(LeaveScene scene, Guid requestId, string action) =>
        $"{scene.Tenant.Url}/requests/{requestId}/{action}";

    private static async Task OkAsync(HttpResponseMessage response) =>
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));

    [Fact]
    public async Task ApprovingNoticesTheEmployee()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");

        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"1\""));

        var notice = Assert.Single(await NoticesAsync(scene, ReviewedEvent));
        var root = notice.Root;
        Assert.Equal(EmployeeUserId(scene), notice.SubjectId);
        Assert.Equal(scene.Tenant.Id, root.GetProperty("tenantId").GetGuid());
        Assert.Equal(requestId, root.GetProperty("requestId").GetGuid());
        Assert.Equal("Approved", root.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("rejectionReason").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("compensatedDays").ValueKind);
        Assert.Equal("2026-12-14", root.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-18", root.GetProperty("endDate").GetString());
        Assert.Equal(ThirteenthOfDecember, root.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal(ReviewedKeys, KeysOf(notice));
        Assert.Equal($"{requestId:N}:Approved", notice.CorrelationId);
    }

    [Fact]
    public async Task RejectingNoticesTheEmployeeWithTheReason()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");

        await OkAsync(await PostAsync(
            reviewer, ReviewUrl(scene, requestId, "reject"), "\"1\"", new { rejectionReason = "  Cierre de inventario  " }));

        var notice = Assert.Single(await NoticesAsync(scene, ReviewedEvent));
        Assert.Equal(EmployeeUserId(scene), notice.SubjectId);
        Assert.Equal("Rejected", notice.Root.GetProperty("outcome").GetString());
        Assert.Equal("Cierre de inventario", notice.Root.GetProperty("rejectionReason").GetString());
        Assert.Equal(ReviewedKeys, KeysOf(notice));
        Assert.Equal($"{requestId:N}:Rejected", notice.CorrelationId);
    }

    [Fact]
    public async Task AnnullingNoticesTheEmployee()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");
        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"1\""));

        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "annul"), "\"2\""));

        var notices = await NoticesAsync(scene, ReviewedEvent);
        Assert.Equal(["Annulled", "Approved"], notices.Select(notice => notice.Root.GetProperty("outcome").GetString()).Order());
        var annulled = notices.Single(notice => notice.Root.GetProperty("outcome").GetString() == "Annulled");
        Assert.Equal(EmployeeUserId(scene), annulled.SubjectId);
        Assert.Equal(JsonValueKind.Null, annulled.Root.GetProperty("rejectionReason").ValueKind);
        Assert.Equal($"{requestId:N}:Annulled", annulled.CorrelationId);
    }

    [Fact]
    public async Task ApprovingAnAbsenceCarriesNoType()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        var fileId = _fixture.Attachments.Seed(
            scene.Tenant.Id, scene.EmployeeId, ThirteenthOfDecember, "soporte-clinica-cardiologia.pdf",
            LeaveAttachmentState.Available);
        const string notes = "Cirugía de rodilla programada";
        var requestId = await RequestIdOfAsync(
            await scene.Employee.PostAsJsonAsync(
                scene.Url,
                new { type = "GeneralIllness", startDate = "2026-12-14", endDate = "2026-12-16", fileId, isExtension = false, notes },
                Ct),
            "2026-12-14");

        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"1\""));

        var notice = Assert.Single(await NoticesAsync(scene, ReviewedEvent));
        Assert.Equal(ReviewedKeys, KeysOf(notice));
        Assert.Equal(JsonValueKind.Null, notice.Root.GetProperty("compensatedDays").ValueKind);
        foreach (var forbidden in new[] { "GeneralIllness", notes, fileId.ToString(), "soporte-clinica-cardiologia.pdf" })
        {
            Assert.DoesNotContain(forbidden, notice.Payload, StringComparison.OrdinalIgnoreCase);
        }
    }

    // La empleada con el permiso de revisar: puede rechazar o anular una solicitud suya, que el dominio no lo impide.
    private static HttpClient EmployeeWhoReviews(LeaveScene scene) =>
        CreateClient(scene.Tenant.Fixture.Factory, EmployeeUserId(scene).ToString(), scene.Tenant.IdText, Manage);

    [Fact]
    public async Task RejectingYourOwnRequestNoticesNobody()
    {
        using var scene = await NewSceneAsync();
        using var self = EmployeeWhoReviews(scene);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");

        await OkAsync(await PostAsync(
            self, ReviewUrl(scene, requestId, "reject"), "\"1\"", new { rejectionReason = "Cambié de planes" }));

        Assert.Empty(await NoticesAsync(scene, ReviewedEvent));
    }

    [Fact]
    public async Task AnnullingYourOwnRequestNoticesNobody()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        using var self = EmployeeWhoReviews(scene);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");
        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"1\""));

        await OkAsync(await PostAsync(self, ReviewUrl(scene, requestId, "annul"), "\"2\""));

        var notice = Assert.Single(await NoticesAsync(scene, ReviewedEvent));
        Assert.Equal("Approved", notice.Root.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task CancellingNoticesNobody()
    {
        using var scene = await NewSceneAsync();
        await SeedApproverAsync(scene, "admin1", "Admin Uno");
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");
        var submitted = await NoticesAsync(scene, SubmittedEvent);

        await OkAsync(await PostAsync(scene.Employee, $"{scene.Url}/{requestId}/cancel", "\"1\""));

        Assert.Empty(await NoticesAsync(scene, ReviewedEvent));
        Assert.Equal(
            submitted.Select(notice => notice.CorrelationId), (await NoticesAsync(scene, SubmittedEvent)).Select(notice => notice.CorrelationId));
    }

    [Fact]
    public async Task AnEmployeeWithoutAnActiveMembershipGetsNoNotice()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");
        await RemoveMembershipOfAsync(scene, EmployeeUserId(scene));

        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"1\""));

        Assert.Empty(await NoticesAsync(scene, ReviewedEvent));
    }

    [Fact]
    public async Task AStaleApprovalWritesNoNotice()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        var requestId = await RequestVacationAsync(scene, "2026-12-14", "2026-12-18");

        var response = await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"9\"");

        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        Assert.Empty(await NoticesAsync(scene, ReviewedEvent));
    }

    private async Task RemoveMembershipOfAsync(LeaveScene scene, Guid userId)
    {
        await using var scope = _fixture.Factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var tenantId = new Modules.Tenancy.Domain.TenantId(scene.Tenant.Id);
        var tenant = await tenancy.Tenants.FindAsync([tenantId], Ct);
        var membership = await tenancy.Memberships.SingleAsync(
            candidate => candidate.TenantId == tenantId && candidate.UserId == userId, Ct);
        membership.Remove(tenant!, DateTimeOffset.UtcNow);
        await tenancy.SaveChangesAsync(Ct);
    }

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
            Assert.Equal(JsonValueKind.Null, root.GetProperty("compensatedDays").ValueKind);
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
        Assert.Equal(JsonValueKind.Null, notice.Root.GetProperty("compensatedDays").ValueKind);
        foreach (var forbidden in new[] { "GeneralIllness", notes, fileId.ToString(), "soporte-clinica-cardiologia.pdf" })
        {
            Assert.DoesNotContain(forbidden, notice.Payload, StringComparison.OrdinalIgnoreCase);
        }
    }

    // Una compensada no lleva fechas propias (guarda la del pedido): el aviso nombra sus días en los dos eventos.
    [Fact]
    public async Task ACompensationNoticesItsDaysOnBothEvents()
    {
        using var scene = await NewSceneAsync();
        using var reviewer = scene.Tenant.Client(Manage);
        await SeedApproverAsync(scene, "admin1", "Admin Uno");

        var response = await scene.Employee.PostAsJsonAsync(
            scene.Url, new { type = "CompensatedVacation", compensatedDays = 4.5m }, Ct);

        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        var requestId = Assert.Single((await JsonOfAsync(response)).GetProperty("requests").EnumerateArray())
            .GetProperty("id").GetGuid();
        var submitted = Assert.Single(await NoticesAsync(scene, SubmittedEvent));
        Assert.Equal(SubmittedKeys, KeysOf(submitted));
        Assert.Equal(4.5m, submitted.Root.GetProperty("compensatedDays").GetDecimal());

        await OkAsync(await PostAsync(reviewer, ReviewUrl(scene, requestId, "approve"), "\"1\""));

        var reviewed = Assert.Single(await NoticesAsync(scene, ReviewedEvent));
        Assert.Equal(ReviewedKeys, KeysOf(reviewed));
        Assert.Equal(4.5m, reviewed.Root.GetProperty("compensatedDays").GetDecimal());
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
