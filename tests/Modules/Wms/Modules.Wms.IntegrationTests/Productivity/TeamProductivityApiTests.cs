using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Infrastructure.Persistence;
using Modules.Wms.Application;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Infrastructure.Persistence;
using Modules.Wms.Domain.Warehousing;
using MembershipId = Modules.Tenancy.Domain.MembershipId;
using TenantModuleKeys = Modules.Tenancy.Domain.TenantModuleKeys;
using static Modules.Wms.IntegrationTests.Availability.AvailabilityApiSupport;
using static Modules.Wms.IntegrationTests.Productivity.MyProductivityApiTests;
using static Modules.Wms.IntegrationTests.Shifts.OperatorShiftApiTests;
using static Modules.Wms.IntegrationTests.Shifts.ShiftExtensionApiTests;
using static Modules.Wms.IntegrationTests.Tasks.TaskApiSupport;
using static Modules.Wms.IntegrationTests.Tasks.TaskTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests.Productivity;

/// <summary>
/// Spec 2026-12-02 de productividad del supervisor §11 contra el esquema real: el resumen de la bodega y el detalle de una persona. Los datos se
/// hacen por la API, como en «Mi día» (<see cref="MyProductivityApiTests"/>), con el reloj movible y la zona de Bogotá. El martes es 2026-12-01.
/// Host propio por prueba: mueve el reloj y algunas cambian servicios o dejan DDL.
/// </summary>
public sealed class TeamProductivityApiTests
{
    private const string LeadSubject = "01900000-0000-7000-8000-0000000000b1";
    private const string OtherLeadSubject = "01900000-0000-7000-8000-0000000000b2";

    private static readonly DateOnly Tuesday = new(2026, 12, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string TeamUrl(Guid warehouseId, string query = "", Guid? member = null, string tenantId = TenantId) =>
        $"{WmsUrl(tenantId)}/warehouses/{warehouseId}/productivity{(member is { } id ? $"/{id}" : string.Empty)}{query}";

    /// <summary>Quien supervisa, sólo con el permiso nuevo: ni <c>wms.task.manage</c> ni permisos de tipo hacen falta.</summary>
    private static HttpClient Lead(Floor f, string subject = LeadSubject) =>
        CreateClient(f.Factory, subject, TenantId, WmsPermissions.ProductivityRead);

    private static async Task<WarehouseProductivityDto> SummaryAsync(HttpClient client, Guid warehouseId, string query = "")
    {
        var response = await client.GetAsync(TeamUrl(warehouseId, query), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await ReadAsync<WarehouseProductivityDto>(response);
    }

    private static async Task<OperatorProductivityDto> DetailAsync(HttpClient client, Guid warehouseId, Guid member, string query = "")
    {
        var response = await client.GetAsync(TeamUrl(warehouseId, query, member), Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await BodyAsync(response));
        return await ReadAsync<OperatorProductivityDto>(response);
    }

    private static async Task DeniedAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        Assert.Equal((HttpStatusCode.Forbidden, "authorization.denied"), (response.StatusCode, await CodeOfAsync(response)));
    }

    /// <summary>Sin el permiso frena la política antes del handler: un 403 sin cuerpo, como en toda la API.</summary>
    private static async Task WithoutThePermissionAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url, Ct);
        Assert.Equal((HttpStatusCode.Forbidden, string.Empty), (response.StatusCode, await BodyAsync(response)));
    }

    private static TeamOperatorDto Row(WarehouseProductivityDto summary, Guid member) =>
        Assert.Single(summary.Operators, row => row.MemberId == member);

    private static Task<long> AuditsAsync(Floor f) =>
        ScalarAsync<long>(f.Database, "SELECT count(*) FROM audit.entries WHERE action = 'wms.productivity.viewed'");

    [Fact]
    public async Task TheSummaryTheDetailAndMyDayAgree()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var beto = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);

        var first = await WorkAsync(f, ana, Local(12, 1, 8, 10), Local(12, 1, 8, 19), lines: 2);
        var second = await WorkAsync(f, ana, Local(12, 1, 8, 30), Local(12, 1, 8, 40));
        await WorkAsync(f, beto, Local(12, 1, 8, 50), Local(12, 1, 8, 55));
        f.Clock.UtcNow = Local(12, 1, 9, 0);
        await PutAsync(ana.Client, "Paused", f.Setup.WarehouseId, "Meal");
        f.Clock.UtcNow = Local(12, 1, 9, 20);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 1, 10, 0);
        using var lead = Lead(f);

        var summary = await SummaryAsync(lead, f.Setup.WarehouseId);
        var detail = await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId);
        var mine = await ReadProductivityAsync(ana.Client, f.Setup.WarehouseId);

        Assert.Equal(
            (f.Setup.WarehouseId, "Today", Tuesday, Tuesday, "America/Bogota", 0),
            (summary.WarehouseId, summary.Period, summary.From, summary.To, summary.TimeZone, summary.UncreditedTasks));
        // 4 líneas en 24 min = 10 por hora; 24 min / 3 tareas = 8.
        Assert.Equal(new TeamFiguresDto(3, 4, 1440, 10, 8), summary.Totals);
        Assert.Equal(2, summary.Operators.Count);
        var row = Row(summary, ana.MemberId);
        Assert.Equal(("Caller", true, 0, 0), (row.Name, row.Active, row.SharedTasks, row.ShiftsElsewhere));
        Assert.Equal(new TeamFiguresDto(2, 3, 1140, 9, 10), row.Figures);
        Assert.Equal(new TeamShiftFiguresDto(1, 1, 100 * 60, 20 * 60, 0, 0), row.Shift);
        Assert.Equal((9, 2), (row.ByType.Count, row.ByType[0].Figures.TasksCompleted));
        // Sin turno iniciado aquí: nulo, no ceros.
        Assert.Null(Row(summary, beto.MemberId).Shift);

        Assert.Equivalent(row, detail.Operator, strict: true);
        Assert.Equal((summary.WarehouseId, summary.Period, summary.From, summary.To), (detail.WarehouseId, detail.Period, detail.From, detail.To));
        Assert.Equal([second.Id, first.Id], detail.Completed.Select(item => item.TaskId));
        Assert.Equal(
            mine.Completed.Select(item => (item.TaskId, item.Number, item.Type, item.LineCount, item.CompletedAt, item.DurationSeconds, false)),
            detail.Completed.Select(
                item => (item.TaskId, item.Number, item.Type, item.LineCount, item.CompletedAt, item.DurationSeconds, item.Shared)));
        Assert.Equal(mine.Mine, new ProductivityFiguresDto(row.Figures.TasksCompleted, row.Figures.LinesPerHour, row.Figures.AvgTaskMinutes));
        Assert.False(detail.CompletedTruncated);
    }

    [Fact]
    public async Task ANightShiftAndAForgottenOneStayInTheirDays()
    {
        // Martes 22:00: Ana entra a la Noche (22:00–06:00) y nadie cierra su turno. Con el cierre automático apagado sigue abierto el jueves.
        var f = await OpenFloorAsync(Local(12, 1, 22, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await ScheduleAsync(f.Setup.Manager, f.Setup.WarehouseId, "Noche", "22:00", "06:00");
        var ana = await SeedOperatorAsync(f.Factory);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        await WorkAsync(f, ana, Local(12, 2, 1, 20), Local(12, 2, 1, 30));
        await WorkAsync(f, ana, Local(12, 3, 10, 0), Local(12, 3, 10, 10));
        f.Clock.UtcNow = Local(12, 3, 12, 0);
        using var lead = Lead(f);

        var tuesday = Row(await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=2026-12-01&to=2026-12-01"), ana.MemberId);
        var wednesday = await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=2026-12-02&to=2026-12-02");
        var thursday = Row(await SummaryAsync(lead, f.Setup.WarehouseId), ana.MemberId);

        // Hasta el cierre con tolerancia (06:30), no hasta el jueves.
        Assert.Equal(1, tuesday.Figures.TasksCompleted);
        Assert.Equal(new TeamShiftFiguresDto(1, 1, (8 * 3600) + 1800, 0, 0, 0), tuesday.Shift);
        Assert.Empty(wednesday.Operators);
        Assert.Equal(1, thursday.Figures.TasksCompleted);
        Assert.Null(thursday.Shift);
    }

    [Fact]
    public async Task ATaskClosedJustBeforeAMidnightShiftCountsOnTheShiftDayInTheTeamAndInMyDay()
    {
        // Tarjeta YH7rd6K2 (opción A, owner 2026-12-03): turno «Medianoche» del miércoles 00:00–08:00. Ana cierra una tarea el martes 23:45 y abre
        // el turno a las 23:50 (ventana de inicio anticipado, 30 min): la tarea es del miércoles, no del martes, en el equipo y en «Mi día».
        var f = await OpenFloorAsync(Local(12, 1, 23, 40));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await ScheduleAsync(f.Setup.Manager, f.Setup.WarehouseId, "Medianoche", "00:00", "08:00", "Wednesday");
        var ana = await SeedOperatorAsync(f.Factory);
        var task = await WorkAsync(f, ana, Local(12, 1, 23, 40), Local(12, 1, 23, 45));
        f.Clock.UtcNow = Local(12, 1, 23, 50);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 2, 1, 0);
        using var lead = Lead(f);

        var wednesday = await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=2026-12-02&to=2026-12-02");
        var tuesday = await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=2026-12-01&to=2026-12-01");
        var mine = await ReadProductivityAsync(ana.Client, f.Setup.WarehouseId);

        var row = Row(wednesday, ana.MemberId);
        Assert.Equal(new DateOnly(2026, 12, 2), mine.From);
        Assert.Equal(task.Id, Assert.Single(mine.Completed).TaskId);
        Assert.Equal(1, row.Figures.TasksCompleted);
        Assert.Equal(mine.Mine, new ProductivityFiguresDto(row.Figures.TasksCompleted, row.Figures.LinesPerHour, row.Figures.AvgTaskMinutes));
        Assert.Equal((0, 0), (tuesday.Totals.TasksCompleted, tuesday.UncreditedTasks));
    }

    [Fact]
    public async Task ATaskClosedBeforeAShiftOpenedEarlyIsNotLostAtTheLowerEdge()
    {
        // Turno «Madrugada» del miércoles 00:15–08:00; Ana lo abre a las 23:45 (30 min antes de la hora programada, la tolerancia) y la tarea se
        // cerró a las 23:20, 25 min antes de la apertura real: es del miércoles en el equipo y en «Mi día», y no desaparece de la lectura.
        var f = await OpenFloorAsync(Local(12, 1, 23, 15));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await ScheduleAsync(f.Setup.Manager, f.Setup.WarehouseId, "Madrugada", "00:15", "08:00", "Wednesday");
        var ana = await SeedOperatorAsync(f.Factory);
        var task = await WorkAsync(f, ana, Local(12, 1, 23, 15), Local(12, 1, 23, 20));
        f.Clock.UtcNow = Local(12, 1, 23, 45);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        f.Clock.UtcNow = Local(12, 2, 1, 0);
        using var lead = Lead(f);

        var wednesday = await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=2026-12-02&to=2026-12-02");
        var mine = await ReadProductivityAsync(ana.Client, f.Setup.WarehouseId);

        Assert.Equal(task.Id, Assert.Single(mine.Completed).TaskId);
        Assert.Equal(1, Row(wednesday, ana.MemberId).Figures.TasksCompleted);
    }

    [Fact]
    public async Task ASupervisorCloseIsUncredited()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var created = await CreateAssignedAsync(f, ana.MemberId, lines: 2);
        var claimed = await ClaimAsync(ana.Client, created.Id);
        f.Clock.UtcNow = Local(12, 1, 10, 5);
        var confirmed = await ConfirmAsync(ana.Client, claimed, claimed.Lines[0], Local(12, 1, 10, 5));
        await ActionAsync(
            f.Setup.Manager, created.Id, $"lines/{claimed.Lines[1].Id}/cancel", new { reason = "Ya no hace falta", version = confirmed.Version });
        using var lead = Lead(f);

        var summary = await SummaryAsync(lead, f.Setup.WarehouseId, "?period=month");

        Assert.Equal(("Month", 1, 0), (summary.Period, summary.UncreditedTasks, summary.Totals.TasksCompleted));
        Assert.Empty(summary.Operators);
    }

    [Fact]
    public async Task SuspendedAndRemovedPeopleStayAsInactive()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var beto = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        await WorkAsync(f, ana, Local(12, 1, 10, 0), Local(12, 1, 10, 10));
        await WorkAsync(f, beto, Local(12, 1, 10, 20), Local(12, 1, 10, 30));
        await using (var scope = f.Factory.Services.CreateAsyncScope())
        {
            var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
            var tenant = await tenancy.Tenants.SingleAsync(row => row.Id == new Modules.Tenancy.Domain.TenantId(Guid.Parse(TenantId)), Ct);
            (await tenancy.Memberships.SingleAsync(row => row.Id == new MembershipId(ana.MemberId), Ct)).Suspend(tenant, f.Clock.UtcNow);
            (await tenancy.Memberships.SingleAsync(row => row.Id == new MembershipId(beto.MemberId), Ct)).Remove(tenant, f.Clock.UtcNow);
            await tenancy.SaveChangesAsync(Ct);
        }

        using var lead = Lead(f);
        var summary = await SummaryAsync(lead, f.Setup.WarehouseId);
        var detail = await DetailAsync(lead, f.Setup.WarehouseId, beto.MemberId);

        foreach (var row in new[] { Row(summary, ana.MemberId), Row(summary, beto.MemberId), detail.Operator })
        {
            Assert.Equal(("Caller", false, 1), (row.Name, row.Active, row.Figures.TasksCompleted));
        }
    }

    [Fact]
    public async Task AnotherWarehouseDoesNotMix()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var other = await CreateWarehouseAsync(f.Setup.Manager, "MED");
        var supplier = (await ListLocationsAsync(f.Setup.Manager, other.Id)).Single(location => location.Code == LocationCodes.Supplier).Id;
        var bin = (await CreateBinAsync(f.Setup.Manager, other.Id, "A", "A-01-02")).Id;
        var destination = (await CreateBinAsync(f.Setup.Manager, other.Id, "B", "B-01-01")).Id;
        await PostAsync(
            f.Factory,
            Batch(f.Setup, Entry(f.Setup, supplier, StockStatus.Available, bin, StockStatus.Available, 10, occurredAt: f.Clock.UtcNow)));
        var ana = await SeedOperatorAsync(f.Factory);

        // Inicia el turno aquí y hace la tarea allá.
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        await WorkAsync(f, ana, Local(12, 1, 8, 10), Local(12, 1, 8, 20), warehouseId: other.Id, from: bin, to: destination);
        f.Clock.UtcNow = Local(12, 1, 9, 0);
        using var lead = Lead(f);

        var here = Row(await SummaryAsync(lead, f.Setup.WarehouseId), ana.MemberId);
        var there = Row(await SummaryAsync(lead, other.Id), ana.MemberId);

        Assert.Equal((0, 3600L, 0), (here.Figures.TasksCompleted, here.Shift!.WorkedSeconds, here.ShiftsElsewhere));
        Assert.Equal((1, 1), (there.Figures.TasksCompleted, there.ShiftsElsewhere));
        Assert.Null(there.Shift);
        Assert.Empty((await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId)).Completed);
    }

    // Cada lectura filtra por tenant: los mismos renglones, movidos a otro tenant, dejan de verse aunque compartan bodega y membresía.
    [Fact]
    public async Task RowsOfAnotherTenantAreNeverRead()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        await WorkAsync(f, ana, Local(12, 1, 8, 10), Local(12, 1, 8, 20));
        f.Clock.UtcNow = Local(12, 1, 8, 30);
        await PutAsync(ana.Client, "Paused", f.Setup.WarehouseId, "Meal");
        f.Clock.UtcNow = Local(12, 1, 9, 0);
        using var lead = Lead(f);
        var foreign = ("other", (object?)Guid.Parse(OtherTenantId));

        Assert.Equal(1800L, Row(await SummaryAsync(lead, f.Setup.WarehouseId), ana.MemberId).Shift!.PausedSeconds);
        await ExecuteAsync(f.Database, "UPDATE wms.operator_availability_events SET tenant_id = @other", foreign);
        Assert.Equal(0L, Row(await SummaryAsync(lead, f.Setup.WarehouseId), ana.MemberId).Shift!.PausedSeconds);
        await ExecuteAsync(f.Database, "UPDATE wms.operator_shifts SET tenant_id = @other", foreign);
        Assert.Null(Row(await SummaryAsync(lead, f.Setup.WarehouseId), ana.MemberId).Shift);
        await ExecuteAsync(f.Database, "UPDATE wms.tasks SET tenant_id = @other", foreign);
        Assert.Empty((await SummaryAsync(lead, f.Setup.WarehouseId)).Operators);
        Assert.Equal(0, (await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId)).Operator.Figures.TasksCompleted);
    }

    [Fact]
    public async Task WhatIsNotYoursIsForbidden()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await SeedTenantAsync(f.Factory, OtherTenantId);
        var outsider = await SeedCallerMembershipAsync(f.Factory, OtherTenantId, OtherSubjectId);
        using var foreignManager = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var foreignWarehouse = await CreateWarehouseAsync(foreignManager, "OTR", OtherTenantId);
        var ana = await SeedOperatorAsync(f.Factory);
        using var lead = Lead(f);
        using var taskManager = CreateClient(f.Factory, LeadSubject, TenantId, WmsPermissions.TaskManage, WmsPermissions.DocumentRead);

        foreach (var member in new Guid?[] { null, ana.MemberId })
        {
            await DeniedAsync(lead, TeamUrl(f.Setup.WarehouseId, member: member, tenantId: OtherTenantId));
            await DeniedAsync(lead, TeamUrl(foreignWarehouse.Id, member: member));
            await DeniedAsync(lead, TeamUrl(Guid.NewGuid(), member: member));
            // Ni el que reparte tareas ni el propio operario ven las cifras de los demás.
            await WithoutThePermissionAsync(taskManager, TeamUrl(f.Setup.WarehouseId, member: member));
            await WithoutThePermissionAsync(ana.Client, TeamUrl(f.Setup.WarehouseId, member: member));
        }

        await DeniedAsync(lead, TeamUrl(f.Setup.WarehouseId, member: outsider));
        await DeniedAsync(lead, TeamUrl(f.Setup.WarehouseId, member: Guid.NewGuid()));
        // La bodega ajena gana al período malo: un 422 confirmaría que se miró.
        await DeniedAsync(lead, TeamUrl(foreignWarehouse.Id, "?period=hoy"));

        // Una persona del tenant sin actividad sí responde, con ceros.
        var empty = await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId);
        Assert.Equal((0, 9, 0, false), (empty.Operator.Figures.TasksCompleted, empty.Operator.ByType.Count, empty.Completed.Count, empty.CompletedTruncated));
        Assert.Null(empty.Operator.Shift);
    }

    [Fact]
    public async Task WithTheModuleOffItIsForbidden()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await SeedTenantAsync(f.Factory, OtherTenantId);
        await SeedCallerMembershipAsync(f.Factory, OtherTenantId, OtherSubjectId);
        using var manager = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, AllPermissions);
        var warehouse = await CreateWarehouseAsync(manager, "OTR", OtherTenantId);
        using var lead = CreateClient(f.Factory, OtherSubjectId, OtherTenantId, WmsPermissions.ProductivityRead);
        var summaryUrl = TeamUrl(warehouse.Id, tenantId: OtherTenantId);
        var detailUrl = TeamUrl(warehouse.Id, member: Guid.NewGuid(), tenantId: OtherTenantId);

        // Control positivo: el mismo cliente, con `wms` prendido, sí lee (un id sin nombre en el detalle es 403 de dominio, no de módulo).
        Assert.Equal(HttpStatusCode.OK, (await lead.GetAsync(summaryUrl, Ct)).StatusCode);
        await DeniedAsync(lead, detailUrl);

        await ExecuteAsync(
            f.Database,
            "DELETE FROM tenancy.tenant_modules WHERE tenant_id = @tenant AND module_key = @key",
            ("tenant", Guid.Parse(OtherTenantId)),
            ("key", TenantModuleKeys.Wms.Value));

        // El permiso lleva RequiredModules [wms]: con el módulo apagado la máscara lo quita y frena la política, antes de que WmsAuthorization
        // (el respaldo) llegue a decir tenancy.module_not_enabled.
        await WithoutThePermissionAsync(lead, summaryUrl);
        await WithoutThePermissionAsync(lead, detailUrl);
    }

    [Fact]
    public async Task ABadPeriodIs422WithItsField()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        using var lead = Lead(f);

        foreach (var member in new Guid?[] { null, ana.MemberId })
        {
            foreach (var (query, fields) in new[]
            {
                ("?period=hoy", "period"),
                ("?period=range", "from,to"),
                ("?period=range&from=ayer&to=2026-12-01", "from"),
                ("?period=range&from=2026-12-02&to=2026-12-01", "from"),
                ("?period=range&from=2026-11-01&to=2026-12-02", "to"),
                ("?from=2026-12-01", "from"),
            })
            {
                var response = await lead.GetAsync(TeamUrl(f.Setup.WarehouseId, query, member), Ct);
                Assert.Equal((HttpStatusCode.UnprocessableEntity, "validation.failed"), (response.StatusCode, await CodeOfAsync(response)));
                Assert.Equal(fields.Split(','), await ErrorKeysAsync(response));
            }
        }

        // Un 422, del resumen o del detalle, no escribe auditoría.
        Assert.Equal(0L, await AuditsAsync(f));

        // Sin límite de antigüedad ni de futuro: las fechas extremas responden vacío, no 500.
        Assert.Empty((await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=0001-01-01&to=0001-01-02")).Operators);
        Assert.Empty((await SummaryAsync(lead, f.Setup.WarehouseId, "?period=range&from=9999-12-30&to=9999-12-31")).Operators);
        Assert.Empty((await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId, "?period=range&from=9999-12-30&to=9999-12-31")).Completed);
    }

    [Fact]
    public async Task RealExtensionsAreCounted()
    {
        var f = await OpenFloorAsync(Local(12, 1, 7, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        await ScheduleAsync(f.Setup.Manager, f.Setup.WarehouseId, "Mañana", "06:00", "14:00");
        var ana = await SeedOperatorAsync(f.Factory);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        // Pasado el aviso de las 14:00 y antes del cierre: extender suma 60 minutos al fin.
        f.Clock.UtcNow = Local(12, 1, 14, 17);
        var extended = await ExtendAsync(ana.Client, Local(12, 1, 14, 0));
        Assert.Equal(HttpStatusCode.OK, extended.StatusCode);
        f.Clock.UtcNow = Local(12, 1, 14, 20);
        using var lead = Lead(f);

        var shift = Row(await SummaryAsync(lead, f.Setup.WarehouseId), ana.MemberId).Shift;
        var detailShift = (await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId)).Operator.Shift;

        Assert.NotNull(shift);
        Assert.Equal((1, 60), (shift.Extensions, shift.ExtendedMinutes));
        Assert.Equal(shift, detailShift);
    }

    [Fact]
    public async Task ATaskTwoPeopleWorkedIsSharedAndWhollyTheClosersOwn()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var beto = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        var created = await CreateAssignedAsync(f, ana.MemberId, lines: 2);
        f.Clock.UtcNow = Local(12, 1, 8, 10);
        var claimed = await ClaimAsync(ana.Client, created.Id);
        f.Clock.UtcNow = Local(12, 1, 8, 15);
        var half = await ConfirmAsync(ana.Client, claimed, claimed.Lines[0], Local(12, 1, 8, 15));
        // El supervisor se la pasa a Beto, que cierra la segunda línea.
        await ActionAsync(f.Setup.Manager, created.Id, "assign", new { memberId = beto.MemberId, reason = "Ana termina su turno", version = half.Version });
        f.Clock.UtcNow = Local(12, 1, 8, 20);
        var taken = await ClaimAsync(beto.Client, created.Id);
        f.Clock.UtcNow = Local(12, 1, 8, 30);
        var done = await ConfirmAsync(beto.Client, taken, taken.Lines.Single(line => line.Id != claimed.Lines[0].Id), Local(12, 1, 8, 30));
        Assert.Equal("Done", done.Status);
        f.Clock.UtcNow = Local(12, 1, 9, 0);
        using var lead = Lead(f);

        var summary = await SummaryAsync(lead, f.Setup.WarehouseId);
        var detail = await DetailAsync(lead, f.Setup.WarehouseId, beto.MemberId);

        // Entera para quien la cerró; Ana, sin crédito ni turno aquí, ni siquiera sale.
        var row = Assert.Single(summary.Operators);
        Assert.Equal((beto.MemberId, 1, 1, 2), (row.MemberId, row.SharedTasks, summary.Totals.TasksCompleted, row.Figures.LineCount));
        var item = Assert.Single(detail.Completed);
        Assert.Equal((created.Id, true), (item.TaskId, item.Shared));
        Assert.Equal(1, detail.Operator.SharedTasks);
        Assert.Empty((await DetailAsync(lead, f.Setup.WarehouseId, ana.MemberId)).Completed);
    }

    // §6: los nombres que lee la pantalla se fijan contra el JSON crudo, no contra los DTO del servidor (renombrar uno junto con su prueba no se vería).
    [Fact]
    public async Task TheJsonFieldNamesAreTheContract()
    {
        var f = await OpenFloorAsync(Local(12, 1, 8, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        await WorkAsync(f, ana, Local(12, 1, 8, 10), Local(12, 1, 8, 19), lines: 2);
        f.Clock.UtcNow = Local(12, 1, 10, 0);
        using var lead = Lead(f);

        var summary = await JsonOfAsync(await lead.GetAsync(TeamUrl(f.Setup.WarehouseId), Ct));
        var detail = await JsonOfAsync(await lead.GetAsync(TeamUrl(f.Setup.WarehouseId, member: ana.MemberId), Ct));

        string[] header = ["warehouseId", "period", "from", "to", "timeZone"];
        string[] figures = ["tasksCompleted", "lineCount", "taskSeconds", "linesPerHour", "avgTaskMinutes"];
        string[] operatorFields = ["memberId", "name", "active", "figures", "sharedTasks", "shift", "shiftsElsewhere", "byType"];
        string[] shiftFields = ["shifts", "openShifts", "workedSeconds", "pausedSeconds", "extensions", "extendedMinutes"];

        Assert.Equal(Sorted([.. header, "totals", "uncreditedTasks", "operators"]), NamesOf(summary));
        Assert.Equal(Sorted(figures), NamesOf(summary.GetProperty("totals")));
        var row = summary.GetProperty("operators")[0];
        Assert.Equal(Sorted(operatorFields), NamesOf(row));
        Assert.Equal(Sorted(figures), NamesOf(row.GetProperty("figures")));
        Assert.Equal(Sorted(shiftFields), NamesOf(row.GetProperty("shift")));
        Assert.Equal(9, row.GetProperty("byType").GetArrayLength());
        Assert.Equal(Sorted(["type", "figures"]), NamesOf(row.GetProperty("byType")[0]));
        Assert.Equal(Sorted(figures), NamesOf(row.GetProperty("byType")[0].GetProperty("figures")));

        Assert.Equal(Sorted([.. header, "operator", "completed", "completedTruncated"]), NamesOf(detail));
        Assert.Equal(Sorted(operatorFields), NamesOf(detail.GetProperty("operator")));
        Assert.Equal(
            Sorted(["taskId", "number", "type", "lineCount", "completedAt", "durationSeconds", "shared"]),
            NamesOf(detail.GetProperty("completed")[0]));

        // Los enums y las fechas viajan como texto: el diccionario lo tiene el frontend.
        Assert.Equal(
            (JsonValueKind.String, JsonValueKind.String, JsonValueKind.String, JsonValueKind.String),
            (summary.GetProperty("period").ValueKind, summary.GetProperty("from").ValueKind, row.GetProperty("byType")[0].GetProperty("type").ValueKind,
             detail.GetProperty("completed")[0].GetProperty("type").ValueKind));
        Assert.Equal(("Today", "2026-12-01"), (summary.GetProperty("period").GetString(), summary.GetProperty("from").GetString()));

        static string[] NamesOf(JsonElement element) => Sorted(element.EnumerateObject().Select(property => property.Name));
        static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task TooManyTasksIs422()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0), services => services.AddSingleton(new TeamProductivityLimits(MaxTasks: 1)));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var beto = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        using var lead = Lead(f);
        await WorkAsync(f, ana, Local(12, 1, 10, 0), Local(12, 1, 10, 10));
        Assert.Equal(1, (await SummaryAsync(lead, f.Setup.WarehouseId)).Totals.TasksCompleted);
        var audited = await AuditsAsync(f);
        await WorkAsync(f, beto, Local(12, 1, 10, 20), Local(12, 1, 10, 30));

        var response = await lead.GetAsync(TeamUrl(f.Setup.WarehouseId, "?period=week"), Ct);

        Assert.Equal(
            (HttpStatusCode.UnprocessableEntity, "wms.productivity.too_many_tasks"), (response.StatusCode, await CodeOfAsync(response)));
        Assert.Contains("Escoge uno más corto", await DetailOfAsync(response), StringComparison.Ordinal);
        Assert.Equal(audited, await AuditsAsync(f));
        // El detalle cuenta sólo las de la persona: cabe.
        Assert.Equal(1, (await DetailAsync(lead, f.Setup.WarehouseId, beto.MemberId, "?period=week")).Operator.Figures.TasksCompleted);

        static async Task<string?> DetailOfAsync(HttpResponseMessage response) =>
            (await JsonOfAsync(response)).GetProperty("detail").GetString();
    }

    // §8.2 (D-2): una fila por actor, recurso, bodega y fechas en cada día local. Refrescar no suma.
    [Fact]
    public async Task AViewIsAuditedOncePerKeyAndLocalDay()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var beto = await SeedOperatorAsync(f.Factory, SecondOperatorSubject);
        using var lead = Lead(f);
        using var otherLead = Lead(f, OtherLeadSubject);
        var warehouse = f.Setup.WarehouseId;
        const string Range = "?period=range&from=2026-11-30&to=2026-12-01";

        async Task AddsAsync(long rows, Func<Task> view)
        {
            var before = await AuditsAsync(f);
            await view();
            Assert.Equal(before + rows, await AuditsAsync(f));
        }

        await AddsAsync(1, () => SummaryAsync(lead, warehouse));
        Assert.Equal(
            ("wms.warehouse", warehouse.ToString(), Guid.Parse(LeadSubject), "Today", "2026-12-01", "2026-12-01", warehouse.ToString()),
            (await AuditTextAsync("resource_type"), await AuditTextAsync("resource_id"),
             await ScalarAsync<Guid>(f.Database, "SELECT actor_id FROM audit.entries WHERE action = 'wms.productivity.viewed'"),
             await AuditTextAsync("changed_fields ->> 'period'"), await AuditTextAsync("changed_fields ->> 'from'"),
             await AuditTextAsync("changed_fields ->> 'to'"), await AuditTextAsync("changed_fields ->> 'warehouseId'")));
        await AddsAsync(0, () => SummaryAsync(lead, warehouse));
        await AddsAsync(1, () => DetailAsync(lead, warehouse, ana.MemberId));
        Assert.Equal(1, await CountAuditEntriesAsync(f.Factory, "wms.productivity.viewed", ana.MemberId.ToString()));
        Assert.Equal(
            1L,
            await ScalarAsync<long>(f.Database, "SELECT count(*) FROM audit.entries WHERE resource_type = 'wms.operator_productivity'"));
        await AddsAsync(0, () => DetailAsync(lead, warehouse, ana.MemberId));
        await AddsAsync(1, () => DetailAsync(lead, warehouse, beto.MemberId));
        await AddsAsync(1, () => SummaryAsync(lead, warehouse, Range));
        await AddsAsync(0, () => SummaryAsync(lead, warehouse, Range));
        await AddsAsync(1, () => SummaryAsync(otherLead, warehouse));

        // Otra bodega es otra clave, también con la misma persona.
        var second = await CreateWarehouseAsync(f.Setup.Manager, "MED");
        await AddsAsync(1, () => DetailAsync(lead, second.Id, ana.MemberId));

        // A las 23:59 de Bogotá (ya miércoles en UTC) sigue siendo el mismo día; a las 00:01, no.
        f.Clock.UtcNow = Local(12, 1, 23, 59);
        await AddsAsync(0, () => SummaryAsync(lead, warehouse, Range));
        f.Clock.UtcNow = Local(12, 2, 0, 1);
        await AddsAsync(1, () => SummaryAsync(lead, warehouse, Range));

        Task<string> AuditTextAsync(string column) =>
            ScalarAsync<string>(f.Database, $"SELECT {column} FROM audit.entries WHERE action = 'wms.productivity.viewed'");
    }

    [Fact]
    public async Task ADeniedOrInvalidRequestIsNotAudited()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        using var lead = Lead(f);

        await WithoutThePermissionAsync(ana.Client, TeamUrl(f.Setup.WarehouseId));
        await DeniedAsync(lead, TeamUrl(Guid.NewGuid()));
        await DeniedAsync(lead, TeamUrl(f.Setup.WarehouseId, member: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await lead.GetAsync(TeamUrl(f.Setup.WarehouseId, "?period=hoy"), Ct)).StatusCode);
        Assert.Equal(0L, await AuditsAsync(f));

        await SummaryAsync(lead, f.Setup.WarehouseId);
        Assert.Equal(1L, await AuditsAsync(f));
    }

    // §8.2: se guarda antes de responder. Con la escritura rota (un trigger de la prueba) no sale ningún dato.
    [Fact]
    public async Task WithoutAnAuditRowThereIsNoData()
    {
        var f = await OpenFloorAsync(Local(12, 1, 10, 0));
        await using var _ = f.Database;
        using var __ = f.Factory;
        var ana = await SeedOperatorAsync(f.Factory);
        var task = await WorkAsync(f, ana, Local(12, 1, 10, 0), Local(12, 1, 10, 10));
        using var lead = Lead(f);
        await ExecuteAsync(
            f.Database,
            """
            CREATE FUNCTION audit.reject_views() RETURNS trigger LANGUAGE plpgsql AS
            $$ BEGIN RAISE EXCEPTION 'audit is down'; END $$;
            CREATE TRIGGER reject_views BEFORE INSERT ON audit.entries
                FOR EACH ROW WHEN (NEW.action = 'wms.productivity.viewed') EXECUTE FUNCTION audit.reject_views();
            """);

        foreach (var member in new Guid?[] { null, ana.MemberId })
        {
            var response = await lead.GetAsync(TeamUrl(f.Setup.WarehouseId, member: member), Ct);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            var body = await BodyAsync(response);
            // El id de la persona sí sale en `instance`: es la ruta que pidió quien llama, no un dato.
            Assert.All(
                new[] { "tasksCompleted", "memberId", "Caller", task.Number, task.Id.ToString() },
                data => Assert.DoesNotContain(data, body, StringComparison.Ordinal));
        }
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Enqueue(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // §9: el número de consultas no crece con la gente ni con las tareas. Se cuentan las de Wms y las de Tenancy (nombres y activos).
    [Fact]
    public async Task TheNumberOfQueriesDoesNotDependOnThePeople()
    {
        var counter = new CommandCounter();
        var f = await OpenFloorAsync(
            Local(12, 1, 8, 0),
            services =>
            {
                services.ConfigureDbContext<WmsDbContext>(options => options.AddInterceptors(counter));
                services.ConfigureDbContext<TenancyDbContext>(options => options.AddInterceptors(counter));
            });
        await using var _ = f.Database;
        using var __ = f.Factory;
        using var lead = Lead(f);
        var ana = await SeedOperatorAsync(f.Factory);
        await PutAsync(ana.Client, "Available", f.Setup.WarehouseId);
        await WorkAsync(f, ana, Local(12, 1, 8, 10), Local(12, 1, 8, 20));
        // Calienta lo que se cachea y deja la auditoría del día escrita.
        await SummaryAsync(lead, f.Setup.WarehouseId);

        async Task<(int Wms, int All)> CountAsync()
        {
            counter.Texts.Clear();
            await SummaryAsync(lead, f.Setup.WarehouseId);
            return (counter.Texts.Count(text => text.Contains("wms.", StringComparison.Ordinal)), counter.Texts.Count);
        }

        var one = await CountAsync();
        foreach (var subject in new[] { SecondOperatorSubject, "01900000-0000-7000-8000-000000000005", "01900000-0000-7000-8000-000000000007" })
        {
            var person = await SeedOperatorAsync(f.Factory, subject);
            await PutAsync(person.Client, "Available", f.Setup.WarehouseId);
            await WorkAsync(f, person, f.Clock.UtcNow.AddMinutes(5), f.Clock.UtcNow.AddMinutes(10));
            await WorkAsync(f, person, f.Clock.UtcNow.AddMinutes(5), f.Clock.UtcNow.AddMinutes(10));
        }

        var four = await CountAsync();

        Assert.Equal(one, four);
        // Bodega, horario, conteo, tareas, líneas, hechos, turnos, extensiones, ajustes y las dos de disponibilidad (más los de la bodega partida).
        Assert.InRange(four.Wms, 8, 14);
    }
}
