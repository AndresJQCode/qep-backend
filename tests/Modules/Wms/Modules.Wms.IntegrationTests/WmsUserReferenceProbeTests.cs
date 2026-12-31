using System.Net;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Modules.Tenancy.Application;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Warehousing;
using Modules.Wms.IntegrationTests.Incidents;
using Modules.Wms.IntegrationTests.Tasks;
using static Modules.Wms.IntegrationTests.AdjustmentTestSupport;
using static Modules.Wms.IntegrationTests.WmsApiHarness;
using static Modules.Wms.IntegrationTests.WmsLedgerSeeding;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// La sonda con la que WMS retiene a un usuario mientras el libro lo nombre, contra Postgres y resuelta del contenedor real,
/// como la consulta la limpieza de usuarios huérfanos. <c>stock_movements.actor_id</c> y
/// <c>adjustments.proposed_by/approved_by/rejected_by</c> guardan el id de la <b>membresía</b> (<c>WmsCaller.RequireAsync</c>); los
/// ajustes anteriores a G-5 guardaban en esas tres el id del <b>usuario</b> (<c>SubjectId</c>).
/// </summary>
public sealed class WmsUserReferenceProbeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<bool> HasReferencesAsync(QepApiFactory factory, Guid userId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var probe = Assert.Single(scope.ServiceProvider.GetServices<IUserReferenceProbe>(), candidate => candidate.Source == "wms");
        return await probe.HasReferencesAsync(userId, Ct);
    }

    [Fact]
    public async Task AMovementActorRetainsTheUserThroughTheMembershipAndNotByTheMembershipIdAsAUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        await PostedAsync(s.Manager, s, s.BinA, 2m);
        var membershipId = await ScalarAsync<Guid>(database, "SELECT actor_id FROM wms.stock_movements LIMIT 1");

        // Los tres sellos del ajuste apuntan a otro: sólo el movimiento nombra al dueño.
        await ExecuteAsync(
            database,
            "UPDATE wms.adjustments SET proposed_by = @stranger, approved_by = @stranger, rejected_by = NULL",
            ("stranger", Guid.CreateVersion7()));

        Assert.True(await HasReferencesAsync(factory, user));
        Assert.False(await HasReferencesAsync(factory, Guid.CreateVersion7()));

        // actor_id es una membresía: ese mismo valor, leído como id de usuario, no retiene a nadie.
        Assert.NotEqual(user, membershipId);
        Assert.False(await HasReferencesAsync(factory, membershipId));
    }

    // Todo por la API: lo que se prueba es qué id escriben hoy las tres acciones.
    [Fact]
    public async Task WhoProposedApprovedOrRejectedAnAdjustmentIsRetained()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        const string proposerUser = "01900000-0000-7000-8000-000000000051";
        const string approverUser = "01900000-0000-7000-8000-000000000052";
        const string rejecterUser = "01900000-0000-7000-8000-000000000053";
        const string bystanderUser = "01900000-0000-7000-8000-000000000054";
        var (_, proposer) = await TaskApiSupport.SeedMemberAsync(
            factory, proposerUser, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentPropose);
        var (_, approver) = await TaskApiSupport.SeedMemberAsync(
            factory, approverUser, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        var (_, rejecter) = await TaskApiSupport.SeedMemberAsync(
            factory, rejecterUser, WmsPermissions.DocumentRead, WmsPermissions.AdjustmentApprove);
        var (_, bystander) = await TaskApiSupport.SeedMemberAsync(factory, bystanderUser, WmsPermissions.DocumentRead);
        using var _p = proposer;
        using var _a = approver;
        using var _r = rejecter;
        using var _b = bystander;
        var approved = await ProposeAsync(proposer, Body(s, [Line(s.BinA, s.VariantId, 3m)]));
        var rejected = await ProposeAsync(proposer, Body(s, [Line(s.BinA, s.VariantId, 2m)]));
        var approval = await ActionRawAsync(approver, approved.Id, "approve", new { version = approved.Version });
        Assert.True(approval.StatusCode == HttpStatusCode.OK, await BodyAsync(approval));
        var rejection = await ActionRawAsync(
            rejecter, rejected.Id, "reject", new { version = rejected.Version, note = "No corresponde" });
        Assert.True(rejection.StatusCode == HttpStatusCode.OK, await BodyAsync(rejection));
        Assert.Equal(0, await ScalarAsync<int>(database, "SELECT count(*)::int FROM wms.stock_movements"));

        Assert.Equal(
            (true, true, true, false),
            (
                await HasReferencesAsync(factory, Guid.Parse(proposerUser)),
                await HasReferencesAsync(factory, Guid.Parse(approverUser)),
                await HasReferencesAsync(factory, Guid.Parse(rejecterUser)),
                await HasReferencesAsync(factory, Guid.Parse(bystanderUser))));
    }

    [Fact]
    public async Task AnAdjustmentFromBeforeMembershipsRetainsItsUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        var stranger = Guid.CreateVersion7();
        await ProposeAsync(s.Manager, Body(s, [Line(s.BinA, s.VariantId, 3m)]));
        Assert.Equal(0, await ScalarAsync<int>(database, "SELECT count(*)::int FROM wms.stock_movements"));

        async Task<bool> WithStampsAsync(string proposedBy, string approvedBy, string rejectedBy)
        {
            await ExecuteAsync(
                database,
                $"UPDATE wms.adjustments SET proposed_by = {proposedBy}, approved_by = {approvedBy}, rejected_by = {rejectedBy}",
                ("user", user),
                ("stranger", stranger));
            return await HasReferencesAsync(factory, user);
        }

        Assert.Equal(
            (true, true, true, false),
            (
                await WithStampsAsync("@user", "NULL", "NULL"),
                await WithStampsAsync("@stranger", "@user", "NULL"),
                await WithStampsAsync("@stranger", "NULL", "@user"),
                await WithStampsAsync("@stranger", "NULL", "NULL")));
    }

    [Fact]
    public async Task AnRfidTagAssignedByTheUserRetainsIt()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var user = Guid.Parse(SubjectId);
        var membershipId = await SeedCallerMembershipAsync(factory);
        Assert.False(await HasReferencesAsync(factory, user));

        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.rfid_tags (id, tenant_id, epc, variant_id, assigned_by, assigned_at)
            VALUES (@id, @t, 'ABCD', @variant, @member, now())
            """,
            ("id", Guid.CreateVersion7()),
            ("t", Guid.Parse(WmsApiHarness.TenantId)),
            ("variant", Guid.CreateVersion7()),
            ("member", membershipId));

        Assert.True(await HasReferencesAsync(factory, user));
    }

    // Tarjeta 974: counted_by guarda la membresía.
    [Fact]
    public async Task ARfidCountByTheUserRetainsIt()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        var membershipId = await ScalarAsync<Guid>(database, "SELECT id FROM tenancy.memberships WHERE user_id = @user", ("user", user));
        Assert.False(await HasReferencesAsync(factory, user));

        await RfidCountTestSupport.InsertCountAsync(database, s.TenantId, s.WarehouseId, s.BinA, membershipId);

        Assert.True(await HasReferencesAsync(factory, user));
    }

    // Las cuatro columnas del motor de tareas guardan la membresía, como actor_id.
    [Fact]
    public async Task AMemberNamedByATaskRetainsTheUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        Guid membership;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IMembershipDirectory>();
            membership = Assert.Single(await directory.ListMembershipIdsByUserAsync(user, Ct));
        }

        var stranger = Guid.CreateVersion7();
        var destination = await TaskTestSupport.CreateDestinationAsync(s);
        await TaskTestSupport.SaveAsync(factory, TaskTestSupport.NewMove(s, s.BinA, destination, createdBy: stranger));

        // Deja todo a nombre de un extraño y, si se pide, una sola columna con la membresía.
        async Task<bool> WithMemberInAsync(string? update)
        {
            await ExecuteAsync(
                database,
                "UPDATE wms.tasks SET created_by = @stranger, assigned_member_id = NULL, claimed_by_member_id = NULL; "
                + "UPDATE wms.task_events SET member_id = @stranger; "
                + update,
                ("stranger", stranger),
                ("member", membership));
            return await HasReferencesAsync(factory, user);
        }

        Assert.Equal(
            (true, true, true, true, false),
            (
                await WithMemberInAsync("UPDATE wms.tasks SET created_by = @member"),
                await WithMemberInAsync("UPDATE wms.tasks SET assigned_member_id = @member"),
                await WithMemberInAsync("UPDATE wms.tasks SET claimed_by_member_id = @member"),
                await WithMemberInAsync("UPDATE wms.task_events SET member_id = @member"),
                await WithMemberInAsync(null)));
    }

    // Las columnas de novedades que nombran a una membresía: quien la reportó, quien la resolvió y los hechos de su historia.
    [Fact]
    public async Task AMemberWhoOnlyReportedAnIncidentRetainsTheUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        Guid membership;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IMembershipDirectory>();
            membership = Assert.Single(await directory.ListMembershipIdsByUserAsync(user, Ct));
        }

        Assert.False(await HasReferencesAsync(factory, user));
        var stranger = Guid.CreateVersion7();
        await IncidentTestSupport.SaveAsync(
            factory, IncidentTestSupport.NewIncident(s, "NOV-PROBE-1", IncidentType.UnreadableLabel, reportedBy: stranger));

        async Task<bool> WithMemberInAsync(string? update)
        {
            await ExecuteAsync(
                database,
                "UPDATE wms.incidents SET reported_by = @stranger, resolved_by = NULL; "
                + "UPDATE wms.incident_events SET member_id = @stranger; "
                + update,
                ("stranger", stranger),
                ("member", membership));
            return await HasReferencesAsync(factory, user);
        }

        Assert.Equal(
            (true, true, true, false),
            (
                await WithMemberInAsync("UPDATE wms.incidents SET reported_by = @member"),
                await WithMemberInAsync("UPDATE wms.incidents SET resolved_by = @member"),
                await WithMemberInAsync("UPDATE wms.incident_events SET member_id = @member"),
                await WithMemberInAsync(null)));
    }

    // Spec 2026-11-30 §4.3 (D-10): el historial de disponibilidad es historia inmutable. Un operario que sólo marcó turno y pausa, sin
    // tocar una tarea, retiene a su usuario; la fila de estado no hace falta (cada una nace con su evento).
    [Fact]
    public async Task AMemberWhoOnlyMarkedTheShiftRetainsTheUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, client) = await TaskApiSupport.SeedOperatorAsync(factory);
        var user = Guid.Parse(TaskApiSupport.OperatorSubject);

        Assert.False(await HasReferencesAsync(factory, user));
        await Availability.AvailabilityApiSupport.PutAsync(client, "Available", warehouse.Id);
        await Availability.AvailabilityApiSupport.PutAsync(client, "Paused", warehouse.Id, "Meal");
        await Availability.AvailabilityApiSupport.PutAsync(client, "OffShift", null);
        // Sólo el historial: la fila de estado se quita para que la prueba no dependa de ella.
        await ExecuteAsync(database, "DELETE FROM wms.operator_availability");

        Assert.True(await HasReferencesAsync(factory, user));
    }

    // Spec 2026-12-01 §4.8 (S2): el turno del operario también es historia y retiene al usuario, aunque se quite su historial de disponibilidad.
    [Fact]
    public async Task AMemberWithOnlyAnOperatorShiftRetainsTheUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, client) = await TaskApiSupport.SeedOperatorAsync(factory);
        var user = Guid.Parse(TaskApiSupport.OperatorSubject);
        await Availability.AvailabilityApiSupport.PutAsync(client, "Available", warehouse.Id);
        await ExecuteAsync(database, "DELETE FROM wms.operator_availability_events");
        await ExecuteAsync(database, "DELETE FROM wms.operator_availability");

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_shifts"));
        Assert.True(await HasReferencesAsync(factory, user));
    }

    // Spec 2026-12-01 §4.8 (S3): la extensión del turno nombra a quien la pidió y también lo retiene. El turno se reasigna a otra membresía
    // (no se puede borrar: la FK en cascada se llevaría la extensión) para que sólo quede la extensión.
    [Fact]
    public async Task AMemberWithOnlyAShiftExtensionRetainsTheUser()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var manager = CreateManager(factory);
        await SeedCallerMembershipAsync(factory);
        var warehouse = await CreateWarehouseAsync(manager);
        var (_, client) = await TaskApiSupport.SeedOperatorAsync(factory);
        var user = Guid.Parse(TaskApiSupport.OperatorSubject);
        await Availability.AvailabilityApiSupport.PutAsync(client, "Available", warehouse.Id);
        await ExecuteAsync(
            database,
            """
            INSERT INTO wms.operator_shift_extensions
                (id, tenant_id, member_id, operator_shift_id, occurred_at, minutes, previous_ends_at, new_ends_at, device_id)
            SELECT gen_random_uuid(), tenant_id, member_id, id, now(), 60, ends_at, ends_at + interval '60 minutes', 'zebra-01'
            FROM wms.operator_shifts
            """);
        await ExecuteAsync(database, "UPDATE wms.operator_shifts SET member_id = gen_random_uuid()");
        await ExecuteAsync(database, "DELETE FROM wms.operator_availability_events");
        await ExecuteAsync(database, "DELETE FROM wms.operator_availability");

        Assert.Equal(1L, await ScalarAsync<long>(database, "SELECT count(*) FROM wms.operator_shift_extensions"));
        Assert.True(await HasReferencesAsync(factory, user));
    }

    // Spec 2026-12-07 (perfil operativo) M-14: quien guardó, activó o reemplazó una versión es historia y retiene al usuario; los
    // memberId dentro del jsonb no cuentan.
    [Fact]
    public async Task AVersionCreatedActivatedOrSupersededByTheUserRetainsIt()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        Guid membership;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IMembershipDirectory>();
            membership = Assert.Single(await directory.ListMembershipIdsByUserAsync(user, Ct));
        }

        var stranger = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var profile = new OperatingProfileSettings(
            new OperatingProfileOverrides(null, null, null, null, null),
            [], 0, 0, ["Bin"], "Fefo", [],
            null,
            // El usuario sólo aparece dentro del jsonb: no retiene.
            [new OperatorQualification(membership, true, null, [], [])],
            [], "SplitAny", [.. OperatingProfileCatalog.Goals]);
        var version = OperatingProfileVersion.Save(
            Guid.CreateVersion7(), s.TenantId, s.WarehouseId, 1, profile, "PRM-ABC123", "1.0.0", stranger, now);
        version.Activate(stranger, now);
        version.Supersede(stranger, now);
        await using (var save = factory.Services.CreateAsyncScope())
        {
            save.ServiceProvider.GetRequiredService<IOperatingProfileRepository>().Add(version);
            await save.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        // Todo a nombre de un extraño y, si se pide, una sola columna con la membresía.
        async Task<bool> WithMemberInAsync(string? update)
        {
            await ExecuteAsync(
                database,
                "UPDATE wms.operating_profile_versions SET created_by = @stranger, activated_by = @stranger, superseded_by = @stranger "
                + "WHERE number = 1; "
                + update,
                ("stranger", stranger),
                ("member", membership));
            return await HasReferencesAsync(factory, user);
        }

        Assert.Equal(
            (true, true, true, false),
            (
                await WithMemberInAsync("UPDATE wms.operating_profile_versions SET created_by = @member WHERE number = 1"),
                await WithMemberInAsync("UPDATE wms.operating_profile_versions SET activated_by = @member WHERE number = 1"),
                await WithMemberInAsync("UPDATE wms.operating_profile_versions SET superseded_by = @member WHERE number = 1"),
                await WithMemberInAsync(null)));
    }

    // Spec 2026-12-07 (reubicación de placas) §3.3: quien calculó, aprobó o descartó una propuesta es historia y retiene al usuario.
    [Fact]
    public async Task AProposalCreatedOrResolvedByTheUserRetainsIt()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        Guid membership;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var directory = scope.ServiceProvider.GetRequiredService<IMembershipDirectory>();
            membership = Assert.Single(await directory.ListMembershipIdsByUserAsync(user, Ct));
        }

        var stranger = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var metrics = new RelocationMetrics(null, null, null);
        var proposal = RelocationProposal.CreateDraft(
            Guid.CreateVersion7(), s.TenantId, s.WarehouseId, RelocationObjective.LessTravel, RelocationScope.All, 10,
            new RelocationRules(false, false), 1, 1, now.AddDays(-90), now, 0, "BuildingCorner", metrics, metrics, [], stranger, now);
        proposal.Discard(stranger, now);
        await using (var save = factory.Services.CreateAsyncScope())
        {
            save.ServiceProvider.GetRequiredService<IRelocationProposalRepository>().Add(proposal);
            await save.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        // Todo a nombre de un extraño y, si se pide, una sola columna con la membresía.
        async Task<bool> WithMemberInAsync(string? update)
        {
            await ExecuteAsync(
                database,
                "UPDATE wms.relocation_proposals SET created_by = @stranger, resolved_by = @stranger WHERE id = @id; " + update,
                ("id", proposal.Id),
                ("stranger", stranger),
                ("member", membership));
            return await HasReferencesAsync(factory, user);
        }

        Assert.Equal(
            (true, true, false),
            (
                await WithMemberInAsync("UPDATE wms.relocation_proposals SET created_by = @member WHERE id = @id"),
                await WithMemberInAsync("UPDATE wms.relocation_proposals SET resolved_by = @member WHERE id = @id"),
                await WithMemberInAsync(null)));
    }

    /// <summary>Spec 2026-12-07 (reubicación asistida por IA) §7.5: <c>intelligence_ai_requests.member_id</c> es una membresía y el
    /// registro nombra a quien preguntó.</summary>
    [Fact]
    public async Task AnAiRequestByTheUserRetainsIt()
    {
        await using var lease = await RentAsync();
        var (database, factory) = lease;
        var s = await ArrangeAsync(database, factory);
        var user = Guid.Parse(SubjectId);
        var membership = await ScalarAsync<Guid>(database, "SELECT id FROM tenancy.memberships WHERE user_id = @user", ("user", user));
        Assert.False(await HasReferencesAsync(factory, user));

        await using (var save = factory.Services.CreateAsyncScope())
        {
            save.ServiceProvider.GetRequiredService<IIntelligenceAiRequestRepository>().Add(IntelligenceAiRequest.Start(
                Guid.CreateVersion7(), s.TenantId, s.WarehouseId, IntelligenceAiKind.Recommendation, membership, null, null,
                DateTimeOffset.UtcNow));
            await save.ServiceProvider.GetRequiredService<IWmsUnitOfWork>().SaveChangesAsync(Ct);
        }

        Assert.True(await HasReferencesAsync(factory, user));
        Assert.False(await HasReferencesAsync(factory, Guid.CreateVersion7()));
    }
}
