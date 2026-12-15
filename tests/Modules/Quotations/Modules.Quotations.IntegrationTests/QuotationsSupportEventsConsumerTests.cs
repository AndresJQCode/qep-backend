using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Messaging;
using Modules.Quotations.Infrastructure.Persistence;
using Modules.Support.Application;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using static Modules.Quotations.IntegrationTests.ProjectQuotationPlanApiTests;
using static Modules.Quotations.IntegrationTests.ProjectQuotationTasksApiTests;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// Quotations consume <c>support.ticket.assignee-released.v1</c> (spec 2026-12-15, CA-3, CA-6, D-9): cuando se reasigna la tarea de
/// estimación en Soporte, el nuevo responsable pasa a ser el estimador de la cotización (edita el alcance) y el anterior deja de serlo
/// (403). El consumidor no confía en el payload para saber quién es el nuevo: relee el responsable vigente en Soporte. Un mensaje que no
/// es una reasignación de una tarea, o que no es de la tarea de estimación, no cambia nada, y el de una empresa en eliminación no
/// escribe nada. Soporte, roles y membresías son de verdad; el worker no corre en el host de prueba y cada prueba vacía el lote a mano.
/// </summary>
public sealed class QuotationsSupportEventsConsumerTests(SharedQuotationsHost sharedHost) : IClassFixture<SharedQuotationsHost>
{
    private const string ReleasedEvent = "support.ticket.assignee-released.v1";
    private const string Consumer = "quotations.support-events";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string TicketUrl(Guid tenantId, Guid taskId) => $"/api/v1/tenants/{tenantId}/support/tickets/{taskId}";

    // Cotización con la tarea de estimación de «Tomás Rueda», generada por la ruta de la cotización.
    private static async Task<(ProjectQuotationDto Quotation, Guid TaskId, string Url)> EstimationTaskForTomasAsync(Setup setup)
    {
        var created = await NewQuotationAsync(setup);
        var url = $"{QuotationsOf(setup.TenantId)}/{created.Id}";
        using var response = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        var task = await JsonOfAsync(response, HttpStatusCode.Created);
        return (created, task.GetProperty("id").GetGuid(), url);
    }

    private static async Task<long> TicketVersionAsync(Setup setup, Guid taskId)
    {
        using var response = await SendAsync(setup.SupportReader, HttpMethod.Get, TicketUrl(setup.TenantId, taskId));
        return (await JsonOfAsync(response, HttpStatusCode.OK)).GetProperty("version").GetInt64();
    }

    // La reasignación de Soporte, con If-Match: es la que publica assignee-released.
    private static async Task ReassignAsync(Setup setup, Guid taskId, Guid assigneeId)
    {
        var version = await TicketVersionAsync(setup, taskId);
        using var response = await SendAsync(
            setup.SupportReader,
            HttpMethod.Put,
            $"{TicketUrl(setup.TenantId, taskId)}/assignee",
            new { assigneeMemberId = assigneeId },
            ifMatch: version.ToString(CultureInfo.InvariantCulture));
        var ticket = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(assigneeId, ticket.GetProperty("assignee").GetProperty("id").GetGuid());
    }

    private static async Task<(Guid EstimatorId, long Version)> QuotationAsync(Setup setup, string url)
    {
        using var response = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var detail = await JsonOfAsync(response, HttpStatusCode.OK);
        return (detail.GetProperty("estimatorMemberId").GetGuid(), detail.GetProperty("version").GetInt64());
    }

    // Lo guardado, leído sin pasar por la API (la empresa en eliminación ya no la sirve).
    private static async Task<(Guid? EstimatorId, long Version)> StoredAsync(QepApiFactory factory, Guid quotationId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var stored = await db.Quotations.AsNoTracking().SingleAsync(candidate => candidate.Id == new QuotationId(quotationId), Ct);
        return (stored.ProjectEstimatorId?.Value, stored.Version);
    }

    // El mensaje escrito a mano con el contrato de Soporte (seis nombres camelCase), como lo dejaría su outbox.
    private static async Task PublishReleasedAsync(
        QepApiFactory factory, Guid tenantId, Guid ticketId, string reason, bool isInternal)
    {
        var json = JsonSerializer.Serialize(new
        {
            ticketId,
            tenantId,
            ticketNumber = "TAR-0001",
            formerAssigneeMemberId = Guid.CreateVersion7(),
            reason,
            isInternal,
        });
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO platform.outbox_messages (id, event_name, payload, correlation_id, occurred_at, attempts)
            VALUES ({Guid.CreateVersion7()}, {ReleasedEvent}, CAST({json} AS jsonb), {ticketId.ToString("D")}, now(), 0)
            """,
            Ct);
    }

    private static async Task DrainAsync(QepApiFactory factory)
    {
        var processor = factory.Services.GetRequiredService<QuotationsSupportEventsProcessor>();
        while (await processor.ProcessBatchAsync(Ct))
        {
        }
    }

    private static async Task<int> PendingAsync(QepApiFactory factory, Guid tenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
        var tenant = tenantId.ToString("D");
        return (await db.Database
            .SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM platform.outbox_messages m
                WHERE m.event_name = {ReleasedEvent} AND m.payload ->> 'tenantId' = {tenant}
                  AND NOT EXISTS (SELECT 1 FROM quotations.inbox_messages i
                                  WHERE i.message_id = m.id AND i.consumer = {Consumer} AND i.processed_at IS NOT NULL)
                """)
            .ToListAsync(Ct)).Single();
    }

    // CA-3: reasignar la tarea de estimación en Soporte le pasa el alcance al nuevo responsable y se lo quita al anterior.
    [Fact]
    public async Task ReassigningTheEstimationTaskHandsTheScopeToTheNewAssignee()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var (created, taskId, url) = await EstimationTaskForTomasAsync(setup);

        await ReassignAsync(setup, taskId, setup.CamilaId);

        // Entre la reasignación y el consumo manda el estimador anterior (D-9); drenar lo mueve.
        Assert.Equal(setup.TomasId, (await QuotationAsync(setup, url)).EstimatorId);
        await DrainAsync(setup.Factory);

        var (estimatorId, version) = await QuotationAsync(setup, url);
        Assert.Equal(setup.CamilaId, estimatorId);
        Assert.Equal(created.Version + 2, version);
        Assert.Contains("quotation.project.estimator_reassigned", await AuditActionsOfAsync(setup.Factory, created.Id));
        Assert.Equal(0, await PendingAsync(setup.Factory, setup.TenantId));

        // Tomás, con sólo projects.read, ya no edita el alcance...
        using var former = CreateClient(
            setup.Factory, setup.TomasUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);
        using var forbidden = await SendAsync(
            former,
            HttpMethod.Put,
            $"{url}/scope",
            CompleteScope(setup.Development),
            "projects_quotation_scope_former_estimator_forbidden.json",
            ifMatch: version.ToString(CultureInfo.InvariantCulture));
        await ProblemAsync(forbidden, HttpStatusCode.Forbidden, "authorization.denied");

        // ...y Camila, también con sólo projects.read, sí.
        using var current = CreateClient(
            setup.Factory, setup.CamilaUserId.ToString(), setup.TenantId.ToString(), ProjectReaderPermissions);
        using var saved = await SendAsync(
            current,
            HttpMethod.Put,
            $"{url}/scope",
            CompleteScope(setup.Development),
            "projects_quotation_scope_by_new_estimation_assignee.json",
            ifMatch: version.ToString(CultureInfo.InvariantCulture));
        await JsonOfAsync(saved, HttpStatusCode.OK);
    }

    // Tarjeta 512 (b): el estimador cambió con support apagado y se desenlazó la tarea; al volver support, la tarea vieja quedó suelta.
    [Fact]
    public async Task AfterChangingTheEstimatorWithSupportOffTheOldTaskNoLongerMovesIt()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var (created, taskId, url) = await EstimationTaskForTomasAsync(setup);
        await DisableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);
        using var changed = await SendAsync(
            setup.Manager,
            HttpMethod.Put,
            url,
            HeaderBody(setup, setup.CamilaId),
            ifMatch: (created.Version + 1).ToString(CultureInfo.InvariantCulture));
        await JsonOfAsync(changed, HttpStatusCode.OK);
        await EnableModuleAsync(setup.Factory, setup.TenantId, TenantModuleKeys.Support);

        using var detail = await SendAsync(
            setup.Manager, HttpMethod.Get, url, evidence: "projects_quotation_detail_support_back_on_unlinked.json");
        var unlinked = await JsonOfAsync(detail, HttpStatusCode.OK);
        Assert.Equal(JsonValueKind.Null, unlinked.GetProperty("estimationTaskId").ValueKind);
        var version = unlinked.GetProperty("version").GetInt64();

        // La tarea vieja sigue en «Tareas» con su origen y ya no es la de estimación.
        using var listed = await SendAsync(setup.Manager, HttpMethod.Get, $"{url}/tasks");
        var row = Assert.Single((await JsonOfAsync(listed, HttpStatusCode.OK)).GetProperty("tasks").EnumerateArray());
        Assert.Equal(taskId, row.GetProperty("id").GetGuid());
        Assert.False(row.GetProperty("isEstimation").GetBoolean());
        using var ticket = await SendAsync(setup.SupportReader, HttpMethod.Get, TicketUrl(setup.TenantId, taskId));
        var origin = (await JsonOfAsync(ticket, HttpStatusCode.OK)).GetProperty("origin");
        Assert.Equal("ProjectQuotation", origin.GetProperty("kind").GetString());
        Assert.Equal(created.Id, origin.GetProperty("id").GetGuid());

        // Reasignarla ya no mueve al estimador ni sube la versión.
        await ReassignAsync(setup, taskId, setup.TomasId);
        await DrainAsync(setup.Factory);
        Assert.Equal((setup.CamilaId, version), await QuotationAsync(setup, url));

        // Y se puede generar otra tarea de estimación.
        using var another = await SendAsync(
            setup.Manager, HttpMethod.Post, $"{url}/tasks", TaskBody(Guid.CreateVersion7(), setup.TomasId, isEstimation: true));
        var generated = await JsonOfAsync(another, HttpStatusCode.Created);
        Assert.True(generated.GetProperty("isEstimation").GetBoolean());
        using var after = await SendAsync(setup.Manager, HttpMethod.Get, url);
        var final = await JsonOfAsync(after, HttpStatusCode.OK);
        Assert.Equal(generated.GetProperty("id").GetGuid(), final.GetProperty("estimationTaskId").GetGuid());
        Assert.Equal(setup.TomasId, final.GetProperty("estimatorMemberId").GetGuid());
    }

    [Fact]
    public async Task TakingTheTaskAlsoMovesTheEstimator()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var (_, taskId, url) = await EstimationTaskForTomasAsync(setup);
        using var camila = CreateClient(
            setup.Factory,
            setup.CamilaUserId.ToString(),
            setup.TenantId.ToString(),
            SupportPermissions.Read,
            SupportPermissions.Manage);

        using var taken = await SendAsync(
            camila,
            HttpMethod.Post,
            $"{TicketUrl(setup.TenantId, taskId)}/take",
            ifMatch: (await TicketVersionAsync(setup, taskId)).ToString(CultureInfo.InvariantCulture));
        var ticket = await JsonOfAsync(taken, HttpStatusCode.OK);
        Assert.Equal(setup.CamilaId, ticket.GetProperty("assignee").GetProperty("id").GetGuid());
        await DrainAsync(setup.Factory);

        Assert.Equal(setup.CamilaId, (await QuotationAsync(setup, url)).EstimatorId);
    }

    // D-10: quien recibe la tarea en Soporte pero no tiene projects.read no gana la escritura del alcance: el estimador queda como está.
    [Fact]
    public async Task AReassignmentToSomeoneWithoutProjectsReadLeavesTheEstimatorAsIs()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        await SeedCustomRoleAsync(setup.Factory, setup.TenantId, "task-only", "Sólo tareas", SupportPermissions.TaskUse);
        var (withoutProjects, _) = await SeedMemberAsync(setup.Factory, setup.TenantId, "Beatriz Bernal", roles: ["task-only"]);
        var (created, taskId, url) = await EstimationTaskForTomasAsync(setup);
        await ReassignAsync(setup, taskId, withoutProjects);
        var before = await QuotationAsync(setup, url);

        await DrainAsync(setup.Factory);

        Assert.Equal(before, await QuotationAsync(setup, url));
        Assert.Equal(setup.TomasId, before.EstimatorId);
        Assert.DoesNotContain("quotation.project.estimator_reassigned", await AuditActionsOfAsync(setup.Factory, created.Id));
        // Procesado sin falla ni reintento: el siguiente lote no lo vuelve a tomar.
        Assert.Equal(0, await PendingAsync(setup.Factory, setup.TenantId));
    }

    // D-9: el consumidor relee el responsable vigente, así que el orden en que llegan los mensajes no importa. Tres reasignaciones
    // (Camila, Tomás, Camila) y los mensajes en orden inverso: el estimador es el responsable de ahora.
    [Fact]
    public async Task TheConsumerRereadsTheCurrentAssignee()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var (_, taskId, url) = await EstimationTaskForTomasAsync(setup);
        await ReassignAsync(setup, taskId, setup.CamilaId);
        await ReassignAsync(setup, taskId, setup.TomasId);
        await ReassignAsync(setup, taskId, setup.CamilaId);
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            var ids = await db.Database
                .SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM platform.outbox_messages
                    WHERE event_name = {ReleasedEvent} AND payload ->> 'ticketId' = {taskId.ToString("D")}
                    ORDER BY occurred_at
                    """)
                .ToListAsync(Ct);
            Assert.Equal(3, ids.Count);
            var oldest = DateTimeOffset.UtcNow.AddMinutes(-1);
            for (var index = 0; index < ids.Count; index++)
            {
                // El primero que se publicó queda de último en la cola.
                var occurredAt = oldest.AddSeconds(ids.Count - index);
                await db.Database.ExecuteSqlAsync(
                    $"UPDATE platform.outbox_messages SET occurred_at = {occurredAt} WHERE id = {ids[index]}", Ct);
            }
        }

        await DrainAsync(setup.Factory);

        Assert.Equal(setup.CamilaId, (await QuotationAsync(setup, url)).EstimatorId);
        Assert.Equal(0, await PendingAsync(setup.Factory, setup.TenantId));
    }

    [Fact]
    public async Task MessagesThatAreNotATaskReassignmentChangeNothing()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var (created, taskId, url) = await EstimationTaskForTomasAsync(setup);
        // La tarea ya es de Camila en Soporte, pero se descarta el mensaje verdadero: sólo cuentan los que se escriben acá.
        await ReassignAsync(setup, taskId, setup.CamilaId);
        await using (var scope = setup.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotationsDbContext>();
            await db.Database.ExecuteSqlAsync(
                $"DELETE FROM platform.outbox_messages WHERE event_name = {ReleasedEvent} AND payload ->> 'ticketId' = {taskId.ToString("D")}",
                Ct);
        }

        var before = await QuotationAsync(setup, url);
        await PublishReleasedAsync(setup.Factory, setup.TenantId, taskId, "Resolved", isInternal: true);
        await PublishReleasedAsync(setup.Factory, setup.TenantId, taskId, "Reassigned", isInternal: false);
        // Una reasignación de una tarea que no es la de estimación de ninguna cotización.
        await PublishReleasedAsync(setup.Factory, setup.TenantId, Guid.CreateVersion7(), "Reassigned", isInternal: true);
        Assert.Equal(3, await PendingAsync(setup.Factory, setup.TenantId));

        await DrainAsync(setup.Factory);

        Assert.Equal(before, await QuotationAsync(setup, url));
        Assert.Equal(setup.TomasId, before.EstimatorId);
        Assert.DoesNotContain("quotation.project.estimator_reassigned", await AuditActionsOfAsync(setup.Factory, created.Id));
        Assert.Equal(0, await PendingAsync(setup.Factory, setup.TenantId));
    }

    // CA-6 (gemela de la de Soporte): el evento de una empresa con su eliminación pedida se marca procesado sin efecto.
    [Fact]
    public async Task AnEventOfATenantBeingDeletedIsProcessedWithoutEffect()
    {
        var setup = await SetUpAsync(sharedHost);
        using var managerClient = setup.Manager;
        using var supportClient = setup.SupportReader;
        var (created, taskId, _) = await EstimationTaskForTomasAsync(setup);
        await ReassignAsync(setup, taskId, setup.CamilaId);
        var before = await StoredAsync(setup.Factory, created.Id);
        Assert.Equal(setup.TomasId, before.EstimatorId);
        await using (var deletionScope = setup.Factory.Services.CreateAsyncScope())
        {
            deletionScope.ServiceProvider.GetRequiredService<ITenantDeletionRepository>().Add(TenantDeletion.Request(
                new Modules.Tenancy.Domain.TenantId(setup.TenantId), "quotations-api-tests", "Quotations API Tests", null, Guid.CreateVersion7(), DateTimeOffset.UtcNow));
            await deletionScope.ServiceProvider.GetRequiredService<ITenancyUnitOfWork>().SaveChangesAsync(Ct);
        }

        await DrainAsync(setup.Factory);

        Assert.Equal(before, await StoredAsync(setup.Factory, created.Id));
        Assert.DoesNotContain("quotation.project.estimator_reassigned", await AuditActionsOfAsync(setup.Factory, created.Id));
        // Procesado: el siguiente lote no lo vuelve a tomar.
        Assert.Equal(0, await PendingAsync(setup.Factory, setup.TenantId));
    }
}
