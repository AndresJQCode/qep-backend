using BuildingBlocks.Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Quotations.Domain;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using static Modules.Quotations.IntegrationTests.QuotationsApiHarness;

namespace Modules.Quotations.IntegrationTests;

/// <summary>
/// <c>AddProjectQuotations</c> (spec 2026-11-26 §5): las columnas son aditivas —lo que ya existe, y lo que inserte un pod
/// viejo o un <c>INSERT</c> crudo, queda <c>Standard</c>—, los <c>CHECK</c> cierran los dos nombres y las columnas retiradas
/// conservan lo guardado. Migra sólo Quotations sobre una base vacía, como <see cref="OrderDateMigrationTests"/>, y termina en
/// la última migración.
/// </summary>
public sealed class ProjectQuotationsMigrationTests
{
    private const string LastMigrationBeforeProjects = "AddOrdersExportLayoutPhoneDialCode";
    private const string LastMigrationBeforeProjectPlan = "AddOrderPickupPoint";
    private const string LastMigrationBeforeEstimationTask = "AddProjectQuotationPlan";
    private const string LastMigrationBeforePricing = "AddProjectEstimationTask";
    private const string LastMigrationBeforeApproval = "AddProjectPlanPricing";
    private const string LastMigrationBeforeApprovalLinks = "AddProjectQuotationApproval";
    private const string LastMigrationBeforePromisedOn = "AllowZeroMinimumUnits";
    private const string LastMigrationBeforeClientResponse = "AddQuotationPromisedOn";
    private const string LastMigrationBeforeChangeRequestCount = "AddProjectClientResponse";
    private const string LastMigrationBeforeFollowUp = "AddApprovalLinkChangeRequestCount";

    private const string TenantId = "01900000-0000-7000-8000-000000007a01";
    private const string MemberId = "01900000-0000-7000-8000-000000007f01";
    private const string OldQuotation = "01900000-0000-7000-8000-000000007101";
    private const string OldOrder = "01900000-0000-7000-8000-000000007201";
    private const string NewQuotation = "01900000-0000-7000-8000-000000007102";
    private const string NewOrder = "01900000-0000-7000-8000-000000007202";
    private const string CreatedAt = "2026-11-20T15:00:00Z";

    private static readonly DateTimeOffset Now = new(2026, 11, 26, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ExistingRowsAreStandardAndARawInsertWithoutKindIsStandard()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeProjects}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));

        Assert.Equal(
            new[] { $"{OldQuotation}|Standard|-|-", $"{NewQuotation}|Standard|-|-" },
            await ListAsync(
                connectionString,
                "SELECT id::text || '|' || kind || '|' || coalesce(project_scope::text, '-') || '|' "
                + "|| coalesce(project_pricing_mode, '-') FROM quotations.quotations ORDER BY id"));
        Assert.Equal(
            new[] { $"{OldOrder}|Standard|-", $"{NewOrder}|Standard|-" },
            await ListAsync(
                connectionString,
                "SELECT id::text || '|' || kind || '|' || coalesce(project_scope::text, '-') "
                + "FROM quotations.orders ORDER BY id"));
    }

    [Fact]
    public async Task TheChecksRejectAnUnknownKindOrMode()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));

        await AssertCheckViolationAsync(
            connectionString, "UPDATE quotations.quotations SET kind = 'Other'", "CK_quotations_kind");
        await AssertCheckViolationAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_pricing_mode = 'Hourly'",
            "CK_quotations_project_pricing_mode");
        await AssertCheckViolationAsync(connectionString, "UPDATE quotations.orders SET kind = 'Other'", "CK_orders_kind");
    }

    // Tarjeta 756: las columnas retiradas conservan lo guardado aunque el documento se cargue y se guarde, y lo nuevo no las
    // escribe.
    [Fact]
    public async Task TheRetiredProjectColumnsAreKeptAndNeverWritten()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        }

        const string scope = """{"items": [], "phases": [], "pricingMode": "Global"}""";
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(
            connectionString,
            $"UPDATE quotations.quotations SET kind = 'Project', project_pricing_mode = 'Global', project_scope = '{scope}'::jsonb; "
            + $"UPDATE quotations.orders SET kind = 'Project', project_scope = '{scope}'::jsonb");

        var (quotation, order) = ConvertedStandard(ProductKind.Physical, "COT-2026-0020", "PED-2026-0020");
        await using (var context = NewContext(connectionString))
        {
            var oldQuotation = await context.Quotations.SingleAsync(
                value => value.Id == new QuotationId(Guid.Parse(OldQuotation)), TestContext.Current.CancellationToken);
            var oldOrder = await context.Orders.SingleAsync(
                value => value.Id == new OrderId(Guid.Parse(OldOrder)), TestContext.Current.CancellationToken);
            oldQuotation.Delete(new MemberId(Guid.Parse(MemberId)), Now);
            oldOrder.UpdateNotes("Nota nueva", Now);
            context.AddRange(quotation, order);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            new[] { $"{OldQuotation}|Project|Global|{scope}", $"{quotation.Id.Value}|Standard|-|-" },
            await ListAsync(
                connectionString,
                "SELECT id::text || '|' || kind || '|' || coalesce(project_pricing_mode, '-') || '|' "
                + "|| coalesce(project_scope::text, '-') FROM quotations.quotations ORDER BY created_at, quotation_number DESC"));
        Assert.Equal(
            new[] { $"{OldOrder}|Project|{scope}|Nota nueva", $"{order.Id.Value}|Standard|-|-" },
            await ListAsync(
                connectionString,
                "SELECT id::text || '|' || kind || '|' || coalesce(project_scope::text, '-') || '|' || coalesce(notes, '-') "
                + "FROM quotations.orders ORDER BY created_at"));
    }

    /// <summary><c>AddQuotationPromisedOn</c> (spec 777): sólo agrega una columna que la base calcula desde <c>project_plan</c>.
    /// Lo que ya existía se lee igual, y lo que escriba en el <c>jsonb</c> un pod viejo, que no conoce la columna, también queda
    /// en ella.</summary>
    [Fact]
    public async Task ThePromisedOnMigrationOnlyAddsAGeneratedColumn()
    {
        const string withoutDate = "01900000-0000-7000-8000-000000007103";
        const string withoutDateOrder = "01900000-0000-7000-8000-000000007203";
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforePromisedOn}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(connectionString, Insert(withoutDate, withoutDateOrder));
        foreach (var (id, promisedOn) in new[] { (NewQuotation, "\"2027-02-01\""), (withoutDate, "null") })
        {
            await ExecuteAsync(
                connectionString,
                "UPDATE quotations.quotations SET project_stage = 'Estimating', project_name = 'Portal de pacientes', "
                + $"project_estimator_id = '{MemberId}', project_plan = "
                + "'{\"name\":\"Portal de pacientes\",\"promisedOn\":" + promisedOn + ",\"stage\":\"Estimating\"}'::jsonb "
                + $"WHERE id = '{id}'");
        }

        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || total::text || '|' || coalesce(project_stage, '-') || '|' "
            + "|| coalesce(project_plan::text, '-') FROM quotations.quotations ORDER BY id";
        const string column =
            "SELECT coalesce(project_promised_on, '-') FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(["-", "2027-02-01", "-"], await ListAsync(connectionString, column));
        Assert.Equal(
            ["ALWAYS"],
            await ListAsync(
                connectionString,
                "SELECT is_generated FROM information_schema.columns WHERE table_schema = 'quotations' "
                + "AND table_name = 'quotations' AND column_name = 'project_promised_on'"));

        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_plan = jsonb_set(project_plan, '{promisedOn}', '\"2027-03-15\"') "
            + $"WHERE id = '{NewQuotation}'");

        Assert.Equal(["-", "2027-03-15", "-"], await ListAsync(connectionString, column));
    }

    /// <summary><c>AddProjectClientResponse</c> (spec 792): agrega una columna <c>jsonb</c> nula y ensancha el detalle del
    /// historial. Ninguna fila cambia al subir. El <c>Down</c> quita la columna y recorta a 500 lo que ya no cabe, sin
    /// fallar.</summary>
    [Fact]
    public async Task TheClientResponseMigrationOnlyAddsAColumnAndWidensTheHistory()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeClientResponse}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Ready', project_name = 'Portal de pacientes', "
            + $"project_estimator_id = '{MemberId}', status = 'Sent', project_plan = "
            + "'{\"name\":\"Portal de pacientes\",\"clientRequest\":\"x\",\"estimatorMemberId\":\"" + MemberId + "\","
            + "\"promisedOn\":null,\"stage\":\"Ready\",\"estimationTaskId\":null,\"estimationStartedAt\":null,"
            + "\"scope\":{\"phases\":[],\"items\":[],\"assumptions\":\"\",\"exclusions\":\"\"}}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");
        var oldText = new string('a', 500);
        await ExecuteAsync(
            connectionString,
            "INSERT INTO quotations.quotation_history (id, quotation_id, event_type, event_at, member_id, details, created_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{NewQuotation}', 'Edited', '{CreatedAt}', '{MemberId}', '{oldText}', '{CreatedAt}')");
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || total::text || '|' || status || '|' || version::text || '|' "
            + "|| coalesce(project_plan::text, '-') FROM quotations.quotations ORDER BY id";
        const string history = "SELECT event_type || '|' || details FROM quotations.quotation_history";
        const string detailsWidth =
            "SELECT character_maximum_length::text FROM information_schema.columns "
            + "WHERE table_schema = 'quotations' AND table_name = 'quotation_history' AND column_name = 'details'";
        const string responseColumn =
            "SELECT data_type || '|' || is_nullable FROM information_schema.columns "
            + "WHERE table_schema = 'quotations' AND table_name = 'quotations' AND column_name = 'project_client_response'";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal([$"Edited|{oldText}"], await ListAsync(connectionString, history));
        Assert.Equal(["jsonb|YES"], await ListAsync(connectionString, responseColumn));
        Assert.Equal(["2100"], await ListAsync(connectionString, detailsWidth));
        Assert.Equal(
            Enumerable.Repeat("-", 2),
            await ListAsync(
                connectionString,
                "SELECT coalesce(project_client_response::text, '-') FROM quotations.quotations ORDER BY id"));
        await using (var reading = NewContext(connectionString))
        {
            var reloaded = await reading.Quotations.SingleAsync(
                value => value.Id == new QuotationId(Guid.Parse(NewQuotation)), TestContext.Current.CancellationToken);
            Assert.Null(reloaded.ProjectClientResponse);
        }

        var longText = new string('b', 2000);
        await ExecuteAsync(connectionString, $"UPDATE quotations.quotation_history SET details = '{longText}'");

        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);

        Assert.Equal([$"Edited|{new string('b', 500)}"], await ListAsync(connectionString, history));
        Assert.Equal(["500"], await ListAsync(connectionString, detailsWidth));
        Assert.Empty(await ListAsync(connectionString, responseColumn));
        Assert.Equal(before, await ListAsync(connectionString, snapshot));
    }

    // Spec 813: el contador de pedidos de cambios llega en cero a los enlaces que ya existen y a los que inserte un pod viejo.
    [Fact]
    public async Task TheChangeRequestCountMigrationOnlyAddsACounterToTheLinks()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeChangeRequestCount}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        static string InsertLink(string hash) =>
            "INSERT INTO quotations.project_approval_links (id, tenant_id, quotation_id, token_hash, quotation_version, created_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{OldQuotation}', '\\x{hash}'::bytea, 2, '{CreatedAt}')";
        await ExecuteAsync(connectionString, InsertLink("0a0b"));
        const string links =
            "SELECT id::text || '|' || tenant_id::text || '|' || quotation_id::text || '|' || encode(token_hash, 'hex') || '|' "
            + "|| quotation_version::text || '|' || created_at::text || '|' || coalesce(revoked_at::text, '-') || '|' "
            + "|| coalesce(approved_at::text, '-') FROM quotations.project_approval_links ORDER BY token_hash";
        const string counterColumn =
            "SELECT data_type || '|' || is_nullable FROM information_schema.columns "
            + "WHERE table_schema = 'quotations' AND table_name = 'project_approval_links' AND column_name = 'change_request_count'";
        const string counters =
            "SELECT change_request_count::text FROM quotations.project_approval_links ORDER BY token_hash";
        var before = await ListAsync(connectionString, links);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, links));
        Assert.Equal(["integer|NO"], await ListAsync(connectionString, counterColumn));
        Assert.Equal(["0"], await ListAsync(connectionString, counters));
        await ExecuteAsync(connectionString, InsertLink("0c0d"));
        Assert.Equal(["0", "0"], await ListAsync(connectionString, counters));
        var withBoth = await ListAsync(connectionString, links);

        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);

        Assert.Empty(await ListAsync(connectionString, counterColumn));
        Assert.Equal(withBoth, await ListAsync(connectionString, links));
    }

    /// <summary><c>AddApprovalLinkFollowUp</c> (spec 796, CA-3): las aperturas y las marcas de aviso llegan en <c>NULL</c> y
    /// <c>follow_up</c> en <c>false</c> a los enlaces que ya existen y a los que inserte un pod viejo, así que las cotizaciones de
    /// antes no se avisan. El <c>Up</c> no toca ningún dato; el <c>Down</c> quita las columnas y deja las filas.</summary>
    [Fact]
    public async Task TheFollowUpMigrationOnlyAddsColumnsAndAnIndex()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeFollowUp}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        static string InsertLink(string hash) =>
            "INSERT INTO quotations.project_approval_links (id, tenant_id, quotation_id, token_hash, quotation_version, created_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{OldQuotation}', '\\x{hash}'::bytea, 2, '{CreatedAt}')";
        await ExecuteAsync(connectionString, InsertLink("0a0b"));
        const string links =
            "SELECT id::text || '|' || tenant_id::text || '|' || quotation_id::text || '|' || encode(token_hash, 'hex') || '|' "
            + "|| quotation_version::text || '|' || created_at::text || '|' || coalesce(revoked_at::text, '-') || '|' "
            + "|| coalesce(approved_at::text, '-') || '|' || change_request_count::text "
            + "FROM quotations.project_approval_links ORDER BY token_hash";
        const string columns =
            "SELECT column_name || '|' || data_type || '|' || is_nullable FROM information_schema.columns "
            + "WHERE table_schema = 'quotations' AND table_name = 'project_approval_links' AND column_name IN "
            + "('first_viewed_at', 'last_viewed_at', 'follow_up', 'awaiting_reply_notified_at', 'expiring_notified_at') "
            + "ORDER BY column_name";
        const string values =
            "SELECT follow_up::text || '|' || coalesce(first_viewed_at::text, '-') || '|' || coalesce(last_viewed_at::text, '-') "
            + "|| '|' || coalesce(awaiting_reply_notified_at::text, '-') || '|' || coalesce(expiring_notified_at::text, '-') "
            + "FROM quotations.project_approval_links ORDER BY token_hash";
        const string index =
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'quotations' "
            + "AND indexname = 'IX_project_approval_links_follow_up'";
        var before = await ListAsync(connectionString, links);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, links));
        Assert.Equal(
            [
                "awaiting_reply_notified_at|timestamp with time zone|YES", "expiring_notified_at|timestamp with time zone|YES",
                "first_viewed_at|timestamp with time zone|YES", "follow_up|boolean|NO",
                "last_viewed_at|timestamp with time zone|YES"
            ],
            await ListAsync(connectionString, columns));
        Assert.Equal(["false|-|-|-|-"], await ListAsync(connectionString, values));
        await ExecuteAsync(connectionString, InsertLink("0c0d"));
        Assert.Equal(["false|-|-|-|-", "false|-|-|-|-"], await ListAsync(connectionString, values));
        var definition = Assert.Single(await ListAsync(connectionString, index));
        Assert.Contains("(tenant_id, id)", definition, StringComparison.Ordinal);
        Assert.Contains("WHERE (follow_up AND (revoked_at IS NULL) AND (approved_at IS NULL))", definition, StringComparison.Ordinal);
        var withBoth = await ListAsync(connectionString, links);

        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);

        Assert.Empty(await ListAsync(connectionString, columns));
        Assert.Empty(await ListAsync(connectionString, index));
        Assert.Equal(withBoth, await ListAsync(connectionString, links));
    }

    // La regla de RequiresShipping en SQL (spec §6.4): un proyecto no se despacha, tampoco sin líneas, y un pedido sin
    // líneas físicas tampoco.
    [Fact]
    public async Task AProjectNeverRequiresShippingInTheListQueries()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var member = new MemberId(Guid.Parse(MemberId));
        var plan = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.Parse(TenantId), "COT-2026-0002", Guid.CreateVersion7(), member,
            new ProjectPlanHeader("Portal", "Un portal de citas.", member.Value, new DateOnly(2027, 2, 1)),
            "COP", customerVatSurplus: false, customerWithholdings: [], member, Now);
        var standard = Draft("COT-2026-0003");
        var (physicalQuotation, physicalOrder) = ConvertedStandard(ProductKind.Physical, "COT-2026-0004", "PED-2026-0002");
        var (serviceQuotation, serviceOrder) = ConvertedStandard(ProductKind.Service, "COT-2026-0005", "PED-2026-0003");
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
            context.AddRange(plan, standard, physicalQuotation, physicalOrder, serviceQuotation, serviceOrder);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var reading = NewContext(connectionString);
        var quotations = await new QuotationRepository(reading, NullLogger<QuotationRepository>.Instance).FindIdsRequiringShippingAsync(
            plan.TenantId, [plan.Id, standard.Id], TestContext.Current.CancellationToken);
        var orders = await new OrderRepository(reading).FindIdsRequiringShippingAsync(
            physicalOrder.TenantId, [physicalOrder.Id, serviceOrder.Id], TestContext.Current.CancellationToken);

        Assert.Equal(new[] { standard.Id.Value }, quotations);
        // El control positivo: la misma consulta sí devuelve el pedido con línea física.
        Assert.Equal(new[] { physicalOrder.Id.Value }, orders);
    }

    /// <summary><c>AddProjectQuotationPlan</c> (spec 2026-12-15 §2): sólo agrega. Lo que ya existía (una estándar y una de
    /// proyecto de noviembre con su alcance) se lee igual y las columnas nuevas quedan en <c>NULL</c>; el <c>CHECK</c> cierra
    /// los nombres de la etapa.</summary>
    [Fact]
    public async Task TheProjectPlanMigrationOnlyAddsNullableColumns()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeProjectPlan}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(
            connectionString,
            $"UPDATE quotations.quotations SET kind = 'Project', project_pricing_mode = 'Global', "
            + "project_scope = '{\"pricingMode\":\"Global\",\"phases\":[],\"items\":[]}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || kind || '|' || total::text || '|' "
            + "|| coalesce(project_scope::text, '-') FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            Enumerable.Repeat("-|-|-|-", 2),
            await ListAsync(
                connectionString,
                "SELECT coalesce(project_plan::text, '-') || '|' || coalesce(project_stage, '-') || '|' "
                + "|| coalesce(project_name, '-') || '|' || coalesce(project_estimator_id::text, '-') "
                + "FROM quotations.quotations ORDER BY id"));
        await AssertCheckViolationAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Other'",
            "CK_quotations_project_stage");
        // Las tres etapas válidas sí pasan.
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Estimating' WHERE quotation_number LIKE '%7101'");
    }

    [Fact]
    public async Task APlanQuotationRoundTripsThroughTheDbContext()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var member = new MemberId(Guid.Parse(MemberId));
        var estimator = Guid.CreateVersion7();
        var roleId = Guid.CreateVersion7();
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.Parse(TenantId), "COT-2026-0010", Guid.CreateVersion7(), member,
            new ProjectPlanHeader("Portal de pacientes", "Un portal \"a la medida\" — con citas", estimator, new DateOnly(2027, 2, 1)),
            "COP", false, [], member, Now);
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [
                    new ProjectPlanPhase(
                        Guid.CreateVersion7(), "Descubrimiento", false,
                        [new ProjectPlanItem(Guid.CreateVersion7(), "Talleres", "Con ventas", [new ProjectPlanEstimate(roleId, 12.5m)])]),
                    new ProjectPlanPhase(Guid.CreateVersion7(), "Opcional", true, []),
                ],
                [new ProjectPlanItem(Guid.CreateVersion7(), "Soporte", null, [])],
                "Supuestos",
                "Exclusiones"),
            member,
            Now);
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
            context.Add(quotation);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var reading = NewContext(connectionString);
        var reloaded = await reading.Quotations.SingleAsync(
            value => value.Id == quotation.Id, TestContext.Current.CancellationToken);

        Assert.Equal(quotation.ProjectPlan, reloaded.ProjectPlan);
        Assert.Equal(ProjectQuotationStage.Estimating, reloaded.ProjectStage);
        Assert.Equal("Portal de pacientes", reloaded.ProjectName);
        Assert.Equal(new MemberId(estimator), reloaded.ProjectEstimatorId);
        // Releer no es un cambio: sin comparador por valor, EF reescribiría el jsonb en cada guardado.
        reading.ChangeTracker.DetectChanges();
        Assert.False(reading.ChangeTracker.HasChanges());
        Assert.Equal(
            "Estimating|Portal de pacientes|Estimating|scope,stage",
            Assert.Single(await ListAsync(
                connectionString,
                "SELECT project_stage || '|' || project_name || '|' || (project_plan ->> 'stage') || '|' "
                + "|| (SELECT string_agg(key, ',' ORDER BY key) FROM jsonb_object_keys(project_plan) AS key "
                + "WHERE key IN ('scope','stage')) FROM quotations.quotations")));
    }

    /// <summary><c>AddProjectEstimationTask</c> (spec 2026-12-15 §2): sólo agrega una columna nula y su índice único parcial. Una
    /// cotización con plan de antes se lee igual (la tarea de estimación en <c>NULL</c>) y dos cotizaciones del mismo tenant no
    /// comparten tarea.</summary>
    [Fact]
    public async Task TheEstimationTaskMigrationOnlyAddsANullableColumn()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeEstimationTask}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Estimating', project_name = 'Portal de pacientes', "
            + $"project_estimator_id = '{MemberId}', project_plan = "
            + "'{\"name\":\"Portal de pacientes\",\"clientRequest\":\"x\",\"estimatorMemberId\":\"" + MemberId + "\","
            + "\"promisedOn\":null,\"stage\":\"Estimating\","
            + "\"scope\":{\"phases\":[],\"items\":[],\"assumptions\":\"\",\"exclusions\":\"\"}}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || total::text || '|' || coalesce(project_stage, '-') || '|' "
            + "|| coalesce(project_plan::text, '-') FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            Enumerable.Repeat("-", 2),
            await ListAsync(
                connectionString,
                "SELECT coalesce(project_estimation_task_id::text, '-') FROM quotations.quotations ORDER BY id"));
        await using var reading = NewContext(connectionString);
        var reloaded = await reading.Quotations.SingleAsync(
            value => value.Id == new QuotationId(Guid.Parse(NewQuotation)), TestContext.Current.CancellationToken);
        Assert.Null(reloaded.ProjectEstimationTaskId);
        Assert.Null(reloaded.ProjectPlan!.EstimationTaskId);
        Assert.Null(reloaded.ProjectPlan.EstimationStartedAt);

        // Las dos cotizaciones son del mismo tenant: la misma tarea de estimación en las dos choca con el índice único.
        var taken = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_estimation_task_id = '01900000-0000-7000-8000-000000007c01' "
            + $"WHERE tenant_id = '{TenantId}'"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, taken.SqlState);
        Assert.Equal("IX_quotations_tenant_estimation_task", taken.ConstraintName);
    }

    [Fact]
    public async Task APlanWithItsEstimationTaskRoundTripsAndIsFoundByTask()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var member = new MemberId(Guid.Parse(MemberId));
        var estimator = new MemberId(Guid.CreateVersion7());
        var taskId = Guid.CreateVersion7();
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.Parse(TenantId), "COT-2026-0012", Guid.CreateVersion7(), member,
            new ProjectPlanHeader("Portal de pacientes", "Un portal", member.Value, null),
            "COP", false, [], member, Now);
        quotation.AssignEstimationTask(taskId, estimator, member, Now);
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
            context.Add(quotation);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var reading = NewContext(connectionString);
        var repository = new QuotationRepository(reading, NullLogger<QuotationRepository>.Instance);
        var found = await repository.FindByEstimationTaskAsync(
            quotation.TenantId, taskId, TestContext.Current.CancellationToken);
        var elsewhere = await repository.FindByEstimationTaskAsync(
            Guid.CreateVersion7(), taskId, TestContext.Current.CancellationToken);
        var unknown = await repository.FindByEstimationTaskAsync(
            quotation.TenantId, Guid.CreateVersion7(), TestContext.Current.CancellationToken);

        Assert.NotNull(found);
        Assert.Equal(quotation.Id, found.Id);
        Assert.Equal(taskId, found.ProjectEstimationTaskId);
        Assert.Equal(taskId, found.ProjectPlan!.EstimationTaskId);
        Assert.Equal(estimator, found.ProjectEstimatorId);
        Assert.Null(elsewhere);
        Assert.Null(unknown);
        Assert.Equal(
            taskId.ToString(),
            Assert.Single(await ListAsync(
                connectionString,
                "SELECT project_estimation_task_id::text FROM quotations.quotations")));
    }

    /// <summary><c>AddProjectPlanPricing</c> (spec 2026-12-15 de precio, D-1): sólo agrega una columna <c>jsonb</c> nula. Una cotización
    /// con plan de la rebanada anterior se lee igual, con el precio en <c>NULL</c>, y su <c>project_plan</c> queda intacto byte a byte:
    /// ningún <c>UPDATE</c> ni relleno en el <c>Up</c>.</summary>
    [Fact]
    public async Task ThePricingMigrationOnlyAddsANullableColumn()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforePricing}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Pricing', project_name = 'Portal de pacientes', "
            + $"project_estimator_id = '{MemberId}', project_plan = "
            + "'{\"name\":\"Portal de pacientes\",\"clientRequest\":\"x\",\"estimatorMemberId\":\"" + MemberId + "\","
            + "\"promisedOn\":null,\"stage\":\"Pricing\",\"estimationTaskId\":null,\"estimationStartedAt\":null,"
            + "\"scope\":{\"phases\":[{\"id\":\"01900000-0000-7000-8000-000000007b01\",\"name\":\"Fase\",\"optional\":false,"
            + "\"price\":null,\"items\":[]}],\"items\":[],\"assumptions\":\"\",\"exclusions\":\"\"}}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || total::text || '|' || coalesce(project_stage, '-') || '|' "
            + "|| coalesce(project_plan::text, '-') FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            Enumerable.Repeat("-", 2),
            await ListAsync(
                connectionString,
                "SELECT coalesce(project_plan_pricing::text, '-') FROM quotations.quotations ORDER BY id"));
        Assert.Equal(
            ["jsonb|YES"],
            await ListAsync(
                connectionString,
                "SELECT data_type || '|' || is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'quotations' AND table_name = 'quotations' AND column_name = 'project_plan_pricing'"));
        await using var reading = NewContext(connectionString);
        var reloaded = await reading.Quotations.SingleAsync(
            value => value.Id == new QuotationId(Guid.Parse(NewQuotation)), TestContext.Current.CancellationToken);
        Assert.Null(reloaded.ProjectPricing);
        Assert.Equal(ProjectQuotationStage.Pricing, reloaded.ProjectPlan!.Stage);
    }

    /// <summary><c>AddProjectQuotationApproval</c> (spec 2026-12-15 de aprobación): sólo agrega una columna <c>jsonb</c> nula. Una cotización
    /// vieja y una con plan se leen igual, con la aprobación en <c>NULL</c>, y ninguna fila cambia: ningún <c>UPDATE</c> ni relleno en el
    /// <c>Up</c>.</summary>
    [Fact]
    public async Task TheApprovalMigrationOnlyAddsANullableColumn()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeApproval}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Ready', project_name = 'Portal de pacientes', "
            + $"project_estimator_id = '{MemberId}', project_plan = "
            + "'{\"name\":\"Portal de pacientes\",\"clientRequest\":\"x\",\"estimatorMemberId\":\"" + MemberId + "\","
            + "\"promisedOn\":null,\"stage\":\"Ready\",\"estimationTaskId\":null,\"estimationStartedAt\":null,"
            + "\"scope\":{\"phases\":[],\"items\":[],\"assumptions\":\"\",\"exclusions\":\"\"}}'::jsonb, "
            + "project_plan_pricing = '{\"mode\":\"PerPhase\",\"globalPrice\":null,\"defaultServiceTypeId\":null,"
            + "\"billingMode\":\"Fixed\",\"rates\":[],\"serviceTypes\":[],\"support\":{\"days\":0,\"price\":null,\"serviceTypeId\":null},"
            + "\"milestones\":[],\"clientView\":{\"showPhasePrices\":true,\"showHours\":false}}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || total::text || '|' || coalesce(project_stage, '-') || '|' "
            + "|| coalesce(project_plan::text, '-') || '|' || coalesce(project_plan_pricing::text, '-') "
            + "FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            Enumerable.Repeat("-", 2),
            await ListAsync(
                connectionString,
                "SELECT coalesce(project_approval::text, '-') FROM quotations.quotations ORDER BY id"));
        Assert.Equal(
            ["jsonb|YES"],
            await ListAsync(
                connectionString,
                "SELECT data_type || '|' || is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'quotations' AND table_name = 'quotations' AND column_name = 'project_approval'"));
        await using var reading = NewContext(connectionString);
        var reloaded = await reading.Quotations.SingleAsync(
            value => value.Id == new QuotationId(Guid.Parse(NewQuotation)), TestContext.Current.CancellationToken);
        Assert.Null(reloaded.ProjectApproval);
        Assert.NotNull(reloaded.ProjectPricing);
    }

    /// <summary><c>AddProjectApprovalLinks</c> (spec 2026-12-15 de envío, D-9): sólo crea la tabla de enlaces. Las cotizaciones de antes
    /// (una vieja y una con plan, con su aprobación) quedan idénticas; la tabla trae sus columnas con su nulabilidad, el índice único
    /// sobre el hash del token y la FK que borra en cascada. Ningún <c>UPDATE</c> ni relleno en el <c>Up</c>.</summary>
    [Fact]
    public async Task TheApprovalLinksMigrationOnlyCreatesItsTable()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        var target = context.Database.GetMigrations()
            .Single(id => id.EndsWith($"_{LastMigrationBeforeApprovalLinks}", StringComparison.Ordinal));
        await migrator.MigrateAsync(target, TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(OldQuotation, OldOrder));
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_stage = 'Ready', project_name = 'Portal de pacientes', "
            + $"project_estimator_id = '{MemberId}', status = 'Approved', project_plan = "
            + "'{\"name\":\"Portal de pacientes\",\"clientRequest\":\"x\",\"estimatorMemberId\":\"" + MemberId + "\","
            + "\"promisedOn\":null,\"stage\":\"Ready\",\"estimationTaskId\":null,\"estimationStartedAt\":null,"
            + "\"scope\":{\"phases\":[],\"items\":[],\"assumptions\":\"\",\"exclusions\":\"\"}}'::jsonb, "
            + "project_approval = '{\"approvedOn\":\"2026-12-15\",\"channel\":\"Phone\",\"recordedBy\":null,"
            + "\"approvedAt\":\"2026-12-15T15:00:00+00:00\",\"acceptedOptionalPhaseIds\":[],\"milestones\":[],\"support\":null}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");
        const string snapshot =
            "SELECT id::text || '|' || quotation_number || '|' || total::text || '|' || status || '|' "
            + "|| coalesce(project_stage, '-') || '|' || coalesce(project_plan::text, '-') || '|' "
            + "|| coalesce(project_approval::text, '-') || '|' || version::text FROM quotations.quotations ORDER BY id";
        var before = await ListAsync(connectionString, snapshot);

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        Assert.Equal(before, await ListAsync(connectionString, snapshot));
        Assert.Equal(
            [
                "id|uuid|NO", "tenant_id|uuid|NO", "quotation_id|uuid|NO", "token_hash|bytea|NO", "quotation_version|bigint|NO",
                "created_at|timestamp with time zone|NO", "revoked_at|timestamp with time zone|YES",
                "approved_at|timestamp with time zone|YES", "change_request_count|integer|NO",
                "awaiting_reply_notified_at|timestamp with time zone|YES", "expiring_notified_at|timestamp with time zone|YES",
                "first_viewed_at|timestamp with time zone|YES", "follow_up|boolean|NO",
                "last_viewed_at|timestamp with time zone|YES"
            ],
            await ListAsync(
                connectionString,
                "SELECT column_name || '|' || data_type || '|' || is_nullable FROM information_schema.columns "
                + "WHERE table_schema = 'quotations' AND table_name = 'project_approval_links' ORDER BY ordinal_position"));
        Assert.Equal(
            "0",
            Assert.Single(await ListAsync(connectionString, "SELECT count(*)::text FROM quotations.project_approval_links")));
        var indexes = await ListAsync(
            connectionString,
            "SELECT indexname || '|' || indexdef FROM pg_indexes "
            + "WHERE schemaname = 'quotations' AND tablename = 'project_approval_links' AND indexname LIKE 'IX\\_%' ORDER BY indexname");
        // Además de los dos del spec, EF crea el de la FK sobre quotation_id; el de seguimiento es del 796.
        Assert.Equal(
            [
                "IX_project_approval_links_follow_up", "IX_project_approval_links_quotation_id",
                "IX_project_approval_links_tenant_quotation", "IX_project_approval_links_token_hash"
            ],
            indexes.Select(index => index.Split('|')[0]));
        Assert.Contains("CREATE INDEX", indexes[2], StringComparison.Ordinal);
        Assert.Contains("(tenant_id, quotation_id)", indexes[2], StringComparison.Ordinal);
        Assert.Contains("CREATE UNIQUE INDEX", indexes[3], StringComparison.Ordinal);
        Assert.Contains("(token_hash)", indexes[3], StringComparison.Ordinal);

        // La FK borra en cascada: borrar la cotización se lleva sus enlaces.
        await ExecuteAsync(
            connectionString,
            "INSERT INTO quotations.project_approval_links (id, tenant_id, quotation_id, token_hash, quotation_version, created_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{NewQuotation}', '\\x0a0b'::bytea, 2, now())");
        var duplicated = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            "INSERT INTO quotations.project_approval_links (id, tenant_id, quotation_id, token_hash, quotation_version, created_at) "
            + $"VALUES ('{Guid.CreateVersion7()}', '{TenantId}', '{NewQuotation}', '\\x0a0b'::bytea, 2, now())"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicated.SqlState);
        Assert.Equal("IX_project_approval_links_token_hash", duplicated.ConstraintName);
        await ExecuteAsync(connectionString, $"DELETE FROM quotations.quotations WHERE id = '{NewQuotation}'");
        Assert.Equal(
            "0",
            Assert.Single(await ListAsync(connectionString, "SELECT count(*)::text FROM quotations.project_approval_links")));
    }

    /// <summary>La aprobación por enlace (rebanada 6) todavía no se escribe, pero un pod de esta rebanada tiene que poder leerla: un
    /// <c>Link</c> sin quien la registró y los montos congelados vuelven iguales por su columna, aparte de <c>project_plan</c>.</summary>
    [Fact]
    public async Task AnApprovalByLinkIsReadFromItsOwnColumn()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewContext(connectionString);
        await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
        await ExecuteAsync(connectionString, Insert(NewQuotation, NewOrder));
        var milestoneId = Guid.CreateVersion7();
        await ExecuteAsync(
            connectionString,
            "UPDATE quotations.quotations SET project_approval = "
            + "'{\"approvedOn\":\"2026-12-15\",\"channel\":\"Link\",\"recordedBy\":null,\"approvedAt\":\"2026-12-15T15:00:00+00:00\","
            + "\"acceptedOptionalPhaseIds\":[],\"milestones\":[{\"id\":\"" + milestoneId + "\",\"name\":\"Al aprobar\","
            + "\"trigger\":\"Approval\",\"phaseId\":null,\"date\":null,\"unit\":\"Percent\",\"amount\":100,\"base\":1000,"
            + "\"taxableBase\":400,\"exemptBase\":600,\"taxAmount\":76}],\"support\":null}'::jsonb "
            + $"WHERE id = '{NewQuotation}'");

        await using var reading = NewContext(connectionString);
        var reloaded = await reading.Quotations.SingleAsync(
            value => value.Id == new QuotationId(Guid.Parse(NewQuotation)), TestContext.Current.CancellationToken);

        var approval = reloaded.ProjectApproval!;
        Assert.Equal(ProjectApprovalChannel.Link, approval.Channel);
        Assert.Null(approval.RecordedBy);
        Assert.Equal(new DateOnly(2026, 12, 15), approval.ApprovedOn);
        var milestone = Assert.Single(approval.Milestones);
        Assert.Equal((milestoneId, 1000m, 400m, 600m, 76m), (milestone.Id, milestone.Base, milestone.TaxableBase, milestone.ExemptBase, milestone.TaxAmount));
        Assert.Null(approval.Support);
    }

    /// <summary>El precio va y vuelve por su columna (D-1): tarifas, fotos de tipos, soporte, hitos y vista del cliente se leen iguales,
    /// los valores de ítem viven en <c>project_plan</c> como siempre y éste no gana campos de precio nuevos.</summary>
    [Fact]
    public async Task APricedPlanRoundTrips()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var member = new MemberId(Guid.Parse(MemberId));
        var role = Guid.CreateVersion7();
        var phaseId = Guid.CreateVersion7();
        var itemId = Guid.CreateVersion7();
        var typeId = Guid.CreateVersion7();
        var variantId = Guid.CreateVersion7();
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.Parse(TenantId), "COT-2026-0013", Guid.CreateVersion7(), member,
            new ProjectPlanHeader("Portal de pacientes", "Un portal", member.Value, null),
            "COP", false, [], member, Now);
        quotation.ReplaceProjectPlanScope(
            ProjectPlanScope.Create(
                [new ProjectPlanPhase(phaseId, "Fase", false, [new ProjectPlanItem(itemId, "Ítem", null, [new ProjectPlanEstimate(role, 10m)])])],
                [],
                string.Empty,
                string.Empty),
            member,
            Now);
        quotation.SubmitProjectScope(member, Now);
        var milestone = new ProjectMilestone(
            Guid.CreateVersion7(), "Al aprobar", ProjectMilestoneTrigger.Approval, null, null, ProjectMilestoneUnit.Percent, 100m);
        var snapshot = new ProjectServiceTypeSnapshot(typeId, "Implantación", variantId, variantId, 19, ProductKind.Service, SalesUnit.Service);
        quotation.ApplyProjectPricing(
            new ProjectPricingEdit(
                ProjectPricingMode.PerPhase,
                null,
                typeId,
                ProjectBillingMode.Fixed,
                [new ProjectRoleRate(role, "Desarrollo", 120_000m)],
                [new ProjectPhasePriceEdit(phaseId, false, 1_000_000m)],
                [new ProjectItemPriceEdit(itemId, null, null)],
                new ProjectSupport(30, 500_000m, typeId),
                [milestone]),
            null,
            new DateOnly(2027, 1, 20),
            MunicipalContext.None,
            [snapshot],
            member,
            Now);
        quotation.SetProjectClientView(new ProjectClientViewSettings(ShowPhasePrices: false, ShowHours: true), member, Now);
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
            context.Add(quotation);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var reading = NewContext(connectionString);
        var reloaded = await reading.Quotations.SingleAsync(
            value => value.Id == quotation.Id, TestContext.Current.CancellationToken);

        Assert.Equal(quotation.ProjectPricing, reloaded.ProjectPricing);
        Assert.Equal(ProjectBillingMode.Fixed, reloaded.ProjectPricing!.BillingMode);
        Assert.Equal([snapshot], reloaded.ProjectPricing.ServiceTypes);
        Assert.Equal([milestone], reloaded.ProjectPricing.Milestones);
        Assert.Equal(new ProjectSupport(30, 500_000m, typeId), reloaded.ProjectPricing.Support);
        Assert.Equal(new ProjectClientViewSettings(false, true), reloaded.ProjectPricing.ClientView);
        Assert.Equal(quotation.ProjectPlan, reloaded.ProjectPlan);
        Assert.Equal(1_000_000m, reloaded.ProjectPlan!.Scope.Phases.Single().Items.Single().Value);
        Assert.Equal(quotation.Subtotal, reloaded.Subtotal);
        // El plan no gana campos de precio: el precio de la fase y el valor del ítem ya eran suyos, y lo nuevo vive en su columna.
        string[] planKeys = ["estimationStartedAt", "estimationTaskId", "name", "clientRequest", "estimatorMemberId", "promisedOn", "scope", "stage"];
        Assert.Equal(
            planKeys.Order(StringComparer.Ordinal),
            (await ListAsync(
                connectionString,
                "SELECT key FROM quotations.quotations, jsonb_object_keys(project_plan) AS key")).Order(StringComparer.Ordinal));
        Assert.StartsWith(
            "{",
            Assert.Single(await ListAsync(
                connectionString, "SELECT project_plan_pricing::text FROM quotations.quotations")));
    }

    // Las dos tablas de comentarios (spec 2026-12-15 §2, D-14): un comentario con sus archivos se guarda y se relee en su orden, un archivo
    // sólo puede estar en un comentario, y borrar la cotización se lleva el hilo (cascada).
    [Fact]
    public async Task ACommentWithFilesRoundTripsAndEachFileIsInOneComment()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        var member = new MemberId(Guid.Parse(MemberId));
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(), Guid.Parse(TenantId), "COT-2026-0011", Guid.CreateVersion7(), member,
            new ProjectPlanHeader("Portal de pacientes", "Un portal", Guid.CreateVersion7(), null),
            "COP", false, [], member, Now);
        var fileB = Guid.CreateVersion7();
        var fileA = Guid.CreateVersion7();
        var comment = ProjectQuotationComment.Create(
            Guid.CreateVersion7(), quotation.TenantId, quotation.Id, member.Value, "Revisa el alcance.",
            [
                new ProjectQuotationCommentFile(fileB, "b.pdf", "application/pdf", 2048),
                new ProjectQuotationCommentFile(fileA, "a.png", "image/png", 99),
            ],
            Now);
        await using (var context = NewContext(connectionString))
        {
            await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
            context.Add(quotation);
            context.Add(comment);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var reading = NewContext(connectionString))
        {
            var reloaded = await new ProjectQuotationCommentRepository(reading).ListAsync(
                quotation.TenantId, quotation.Id, TestContext.Current.CancellationToken);

            var single = Assert.Single(reloaded);
            Assert.Equal(("Revisa el alcance.", member.Value), (single.Text, single.AuthorMemberId));
            Assert.Equal(
                [(fileB, 0, "b.pdf", "application/pdf", 2048L), (fileA, 1, "a.png", "image/png", 99L)],
                single.Files.Select(file => (file.FileId, file.Position, file.FileName, file.MimeType, file.SizeBytes)));
            Assert.True(await new ProjectQuotationCommentRepository(reading).HasFileAsync(
                quotation.TenantId, quotation.Id, fileA, TestContext.Current.CancellationToken));
            Assert.False(await new ProjectQuotationCommentRepository(reading).HasFileAsync(
                Guid.CreateVersion7(), quotation.Id, fileA, TestContext.Current.CancellationToken));
        }

        // El mismo archivo en otro comentario choca con el único sobre file_id (por nombre de índice, QuotationsUnitOfWork).
        var duplicated = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(
            connectionString,
            $"""
            INSERT INTO quotations.project_quotation_comments (id, tenant_id, quotation_id, author_member_id, text, created_at)
            VALUES ('{Guid.CreateVersion7()}', '{quotation.TenantId}', '{quotation.Id.Value}', '{MemberId}', 'Otro', now());
            INSERT INTO quotations.project_quotation_comment_files (comment_id, file_id, position, file_name, mime_type, size_bytes)
            SELECT id, '{fileA}', 0, 'a.png', 'image/png', 99 FROM quotations.project_quotation_comments WHERE text = 'Otro';
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicated.SqlState);
        Assert.Equal("IX_project_quotation_comment_files_file", duplicated.ConstraintName);

        // Una cotización borrada se lleva su hilo.
        await ExecuteAsync(connectionString, $"DELETE FROM quotations.quotations WHERE id = '{quotation.Id.Value}'");
        Assert.Equal(
            "0|0",
            Assert.Single(await ListAsync(
                connectionString,
                "SELECT (SELECT count(*) FROM quotations.project_quotation_comments) || '|' "
                + "|| (SELECT count(*) FROM quotations.project_quotation_comment_files)")));
    }

    private static (Quotation Quotation, Order Order) ConvertedStandard(
        ProductKind lineKind, string quotationNumber, string orderNumber)
    {
        var member = new MemberId(Guid.Parse(MemberId));
        var quotation = Draft(quotationNumber);
        quotation.AddItem(
            QuotationItemId.New(), Guid.CreateVersion7(), Guid.CreateVersion7(), 1m, 100_000m, 0m, 19, member, Now, lineKind);
        quotation.ConvertToOrder(member, Now, QuotationProductSnapshot.None);
        var order = Order.FromQuotation(
            OrderId.New(), quotation.TenantId, orderNumber, quotation, null, member, [], Now,
            orderDate: DateOnly.FromDateTime(Now.UtcDateTime));

        return (quotation, order);
    }

    private static Quotation Draft(string number) =>
        Quotation.Create(
            QuotationId.New(), Guid.Parse(TenantId), number, Guid.CreateVersion7(),
            new MemberId(Guid.Parse(MemberId)), new DateOnly(2026, 12, 31), paymentMethod: null, notes: null,
            QuotationParties.Empty,
            new QuotationBillingAccount
            {
                CompanyId = Guid.CreateVersion7(),
                BankName = "Bancolombia",
                AccountNumber = "7542",
                Currency = "COP",
                Country = "CO",
            },
            "COP", customerVatSurplus: false, customerWithholdings: [], MunicipalContext.None,
            new MemberId(Guid.Parse(MemberId)), Now);

    // Las columnas obligatorias de las dos tablas antes de AddProjectQuotations, sin kind: lo que escriben un pod viejo y
    // los INSERT crudos del repositorio.
    private static string Insert(string quotationId, string orderId) => $"""
        INSERT INTO quotations.quotations (
            id, tenant_id, quotation_number, client_id, advisor_id, status, created_at, valid_until, currency, payment_method,
            subtotal, tax_percentage, tax_amount, discount_amount, total, billing_uses_business_name, is_store_pickup, is_retail,
            bills_to_final_consumer, customer_vat_surplus, retention_amount, net_total, notes, created_by, updated_by,
            updated_at, version)
        VALUES (
            '{quotationId}', '{TenantId}', 'COT-{quotationId[^5..]}', '{MemberId}', '{MemberId}', 'Draft', '{CreatedAt}',
            '2026-12-01', 'COP', 'Transferencia', 100000.00, 19.00, 19000.00, 0.00, 119000.00, false, false, false, false, false,
            0.00, 119000.00, NULL, '{MemberId}', '{MemberId}', '{CreatedAt}', 1);
        INSERT INTO quotations.orders (
            id, tenant_id, order_number, quotation_id, status, payment_status, fulfillment_status, source, notes, converted_at,
            converted_by, order_date, created_at, updated_at, version, client_id, advisor_id, currency, payment_method, subtotal,
            tax_percentage, tax_amount, discount_amount, total, bills_to_final_consumer, billing_uses_business_name,
            is_store_pickup, is_retail, customer_vat_surplus, retention_amount, net_total, billing_company_id, billing_bank_name,
            billing_account_number, billing_account_currency, billing_company_country)
        VALUES (
            '{orderId}', '{TenantId}', 'PED-{orderId[^5..]}', NULL, 'Open', 'PaymentPending', 'NotPrepared', 'Manual', NULL,
            '{CreatedAt}', '{MemberId}', '2026-11-20', '{CreatedAt}', '{CreatedAt}', 1, '{MemberId}', '{MemberId}', 'COP',
            'Transferencia', 100000.00, 19.00, 19000.00, 0.00, 119000.00, false, false, false, false, false, 0.00, 119000.00,
            '{MemberId}', 'Bancolombia', '7542', 'COP', 'CO');
        """;

    private static async Task AssertCheckViolationAsync(string connectionString, string sql, string constraint)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync(connectionString, sql));

        Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        Assert.Equal(constraint, error.ConstraintName);
    }

    private static QuotationsDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<QuotationsDbContext>()
            .UseNpgsql(
                connectionString,
                npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "quotations"))
            .Options);

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string[]> ListAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            rows.Add(reader.GetString(0));
        }

        return [.. rows];
    }
}
