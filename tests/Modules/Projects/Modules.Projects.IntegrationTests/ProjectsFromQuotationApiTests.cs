using System.Net;
using System.Text.Json;
using BuildingBlocks.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>Spec 2026-12-19, pasos 5 y 6: la vista previa y la creación del proyecto desde la cotización aprobada. Los esperados son los
/// literales del seed de <see cref="ProjectsQuotationSeed"/>, no lo que calcula el código.</summary>
public sealed class ProjectsFromQuotationApiTests
{
    private static string Preview(Guid quotationId) => $"{ProjectsUrl()}/quotations/{quotationId}/project-preview";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task ThePreviewShowsTheEpicsAndTheExcludedOptionalPhase()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Get, Preview(setup.Quotation.Id), evidenceFile: "projects_project_preview.json");

        var body = await JsonOfAsync(response, HttpStatusCode.OK);
        Assert.Equal(setup.Quotation.Number, body.GetProperty("quotationNumber").GetString());
        Assert.Equal("Portal de pacientes", body.GetProperty("name").GetString());
        Assert.Equal("Verde Esencial S.A.S.", body.GetProperty("customerName").GetString());
        Assert.Equal(setup.Members.Lead.MembershipId, body.GetProperty("leadMemberId").GetGuid());
        var epics = body.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([DiscoveryPhase, MobilePhase], epics.Select(epic => epic.GetProperty("phaseId").GetGuid()));
        Assert.Equal(
            ["Talleres con el cliente", "Mapa de procesos"],
            epics[0].GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("title").GetString()));
        Assert.Equal(
            [WorkshopsItem, ProcessMapItem],
            epics[0].GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("itemId").GetGuid()));
        Assert.Equal(
            ["App iOS y Android"],
            epics[1].GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("title").GetString()));
        var excluded = Assert.Single(body.GetProperty("excludedOptionalPhases").EnumerateArray());
        Assert.Equal(IntegrationsPhase, excluded.GetProperty("phaseId").GetGuid());
        Assert.Equal("Integraciones", excluded.GetProperty("name").GetString());
        var loose = Assert.Single(body.GetProperty("looseStories").EnumerateArray());
        Assert.Equal(TrainingItem, loose.GetProperty("itemId").GetGuid());
        Assert.Equal("Capacitación", loose.GetProperty("title").GetString());
    }

    [Fact]
    public async Task ThePreviewOfAMissingQuotationIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Get, Preview(Guid.CreateVersion7()), evidenceFile: "projects_preview_quotation_not_found.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("projects.quotation.not_found", (await ProblemOfAsync(response)).Code);
    }

    [Fact]
    public async Task ThePreviewNeedsProjectsManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, Preview(Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static string FromQuotation => $"{ProjectsUrl()}/from-quotation";

    private static object CreateBody(Guid quotationId, Guid responsibleMemberId, string name = "Portal de pacientes") =>
        new { quotationId, name, responsibleMemberId };

    [Fact]
    public async Task CreatingFromTheApprovedQuotationBuildsTheBoard()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);

        using var response = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Worker.MembershipId),
            evidenceFile: "projects_create_from_quotation.json");

        var board = await JsonOfAsync(response, HttpStatusCode.Created);
        var id = board.GetProperty("id").GetGuid();
        Assert.Equal($"/api/v1/tenants/{TenantId}/projects/{id}", response.Headers.Location!.ToString());
        Assert.Equal("Portal de pacientes", board.GetProperty("name").GetString());
        Assert.Equal("Active", board.GetProperty("status").GetString());
        Assert.Equal(1, board.GetProperty("version").GetInt64());
        Assert.Equal(setup.CustomerId, board.GetProperty("customerId").GetGuid());
        Assert.Equal("Verde Esencial S.A.S.", board.GetProperty("customerName").GetString());
        Assert.Equal(setup.Quotation.Id, board.GetProperty("quotationId").GetGuid());
        Assert.Equal(setup.Quotation.Number, board.GetProperty("quotationNumber").GetString());
        Assert.Equal(setup.Members.Worker.MembershipId, board.GetProperty("responsibleMemberId").GetGuid());
        Assert.Equal("Walter Trabajador", board.GetProperty("responsibleName").GetString());
        Assert.Equal(0, board.GetProperty("storiesDone").GetInt32());
        Assert.Equal(4, board.GetProperty("storiesTotal").GetInt32());

        var epics = board.GetProperty("epics").EnumerateArray().ToList();
        Assert.Equal(["Descubrimiento", "App móvil"], epics.Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal([1, 2], epics.Select(epic => epic.GetProperty("position").GetInt32()));
        Assert.Equal([DiscoveryPhase, MobilePhase], epics.Select(epic => epic.GetProperty("sourcePhaseId").GetGuid()));
        var stories = board.GetProperty("stories").EnumerateArray().ToList();
        Assert.Equal(["HU-1", "HU-2", "HU-3", "HU-4"], stories.Select(story => story.GetProperty("key").GetString()));
        Assert.Equal(
            ["Talleres con el cliente", "Mapa de procesos", "App iOS y Android", "Capacitación"],
            stories.Select(story => story.GetProperty("title").GetString()));
        var discovery = epics[0].GetProperty("id").GetGuid();
        var mobile = epics[1].GetProperty("id").GetGuid();
        Assert.Equal(
            [discovery, discovery, mobile, null],
            stories.Select(story => story.GetProperty("epicId").ValueKind == JsonValueKind.Null ? (Guid?)null : story.GetProperty("epicId").GetGuid()));
        Assert.All(stories, story =>
        {
            Assert.Equal("ToDo", story.GetProperty("column").GetString());
            Assert.Equal(0, story.GetProperty("loggedMinutes").GetInt32());
            Assert.False(story.GetProperty("outOfScope").GetBoolean());
            Assert.Equal(JsonValueKind.Null, story.GetProperty("assigneeMemberId").ValueKind);
        });
        Assert.Equal(0, board.GetProperty("outOfScopeCount").GetInt32());
        // El cliente que crea el proyecto gestiona pero no trabaja el tablero: sólo ve las acciones de gestionar.
        Assert.Equal(
            ["CreateStory", "CreateEpic", "RenameEpic", "AddOptionalPhase", "Update", "Pause", "Close", "Cancel"],
            board.GetProperty("allowedActions").EnumerateArray().Select(action => action.GetString()));

        // Cada historia guarda el ítem del que nació y su tipo de servicio.
        await using var scope = factory.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(TenantId), id, TestContext.Current.CancellationToken);
        Assert.NotNull(saved);
        var byNumber = saved.Stories.OrderBy(story => story.Number).ToList();
        Assert.Equal([WorkshopsItem, ProcessMapItem, AppItem, TrainingItem], byNumber.Select(story => story.SourceItemId));
        Assert.Equal(
            [DevelopmentServiceType, DevelopmentServiceType, MobileServiceType, DevelopmentServiceType],
            byNumber.Select(story => story.ServiceTypeId));
        Assert.Equal(1, await CountAuditEntriesAsync(factory, "projects.project.created", id.ToString()));
    }

    [Fact]
    public async Task CreatingTwiceIs409()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var body = CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId);
        using var first = await SendAsync(manager, HttpMethod.Post, FromQuotation, body);
        var firstId = (await JsonOfAsync(first, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var second = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, body, evidenceFile: "projects_from_quotation_conflict_project_id.json");

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("projects.project.quotation_has_project", (await ProblemOfAsync(second)).Code);
        Assert.Equal(firstId, (await ProblemExtensionAsync(second, "projectId")).GetGuid());
    }

    [Fact]
    public async Task ThePreviewOfAQuotationWithProjectIs409WithItsProjectId()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId));
        var id = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();

        using var preview = await SendAsync(
            manager, HttpMethod.Get, $"{ProjectsUrl()}/quotations/{setup.Quotation.Id}/project-preview",
            evidenceFile: "projects_preview_conflict_project_id.json");

        Assert.Equal(HttpStatusCode.Conflict, preview.StatusCode);
        Assert.Equal("projects.project.quotation_has_project", (await ProblemOfAsync(preview)).Code);
        Assert.Equal(id, (await ProblemExtensionAsync(preview, "projectId")).GetGuid());
    }

    [Fact]
    public async Task TwoCreationsAtOnceLeaveOneProject()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var body = CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId);

        var responses = await Task.WhenAll(
            SendAsync(manager, HttpMethod.Post, FromQuotation, body),
            SendAsync(manager, HttpMethod.Post, FromQuotation, body));
        using var one = responses[0];
        using var two = responses[1];

        // Si una responde 500, el mensaje trae los dos cuerpos y la excepción guardada en platform.request_failures (tarjeta 682).
        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Created, HttpStatusCode.Conflict], responses);
        // La que pierde, también cuando la separa el índice único, dice cuál ganó.
        var created = responses.Single(response => response.StatusCode == HttpStatusCode.Created);
        var conflict = responses.Single(response => response.StatusCode == HttpStatusCode.Conflict);
        var winnerId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal("projects.project.quotation_has_project", (await ProblemOfAsync(conflict)).Code);
        Assert.Equal(winnerId, (await ProblemExtensionAsync(conflict, "projectId")).GetGuid());
        await using var scope = factory.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .ListAsync(Guid.Parse(TenantId), Project.LiveStatuses, null, TestContext.Current.CancellationToken);
        Assert.Single(rows, row => row.QuotationId == setup.Quotation.Id);
    }

    // Tarjeta 682, D-1: las dos peticiones pasan la compuerta y esperan juntas el candado del cliente; sólo el índice único las separa.
    [Fact]
    public async Task TwoCreationsPastTheGateAreSeparatedByTheIndex()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        var connectionString = database.GetConnectionString();
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var body = CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId);
        var tenant = Guid.Parse(TenantId);
        var key = CustomerReferenceLock.KeyFor(tenant, setup.CustomerId);
        var (connection, transaction) = await HoldExclusiveAsync(connectionString, tenant, setup.CustomerId);
        await using var _c = connection;
        await using var _t = transaction;

        var first = SendAsync(manager, HttpMethod.Post, FromQuotation, body);
        await AdvisoryLockQueue.WaitAsync(connectionString, key, 1, first);
        var second = SendAsync(manager, HttpMethod.Post, FromQuotation, body);
        await AdvisoryLockQueue.WaitAsync(connectionString, key, 2, second);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);

        using var one = await first;
        using var two = await second;
        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Created, HttpStatusCode.Conflict], one, two);
        var created = one.StatusCode == HttpStatusCode.Created ? one : two;
        var conflict = one.StatusCode == HttpStatusCode.Created ? two : one;
        var winnerId = (await JsonOfAsync(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        Assert.Equal("projects.project.quotation_has_project", (await ProblemOfAsync(conflict)).Code);
        Assert.Equal(winnerId, (await ProblemExtensionAsync(conflict, "projectId")).GetGuid());
    }

    /// <summary>La rival de un interbloqueo real (tarjeta 682, D-2): escribe (sin confirmar) un proyecto de la misma cotización, con un
    /// <c>deadlock_timeout</c> largo para que Postgres aborte al alta y no a ella, y deja armado el gancho <c>BeforeSave</c>: ya con el candado
    /// compartido del cliente en poder del alta, la rival pide el exclusivo (sin esperarlo) y el alta, que espera a la fila de la rival en el índice
    /// único, queda detrás de ella. <see cref="PendingLock"/> es esa petición del exclusivo; <see cref="Transaction"/> es la de la rival, que cada
    /// prueba deshace o confirma.</summary>
    private sealed class DeadlockRival : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;

        private Task? _pendingLock;

        private DeadlockRival(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            Transaction = transaction;
        }

        public NpgsqlTransaction Transaction { get; }

        /// <summary>La petición del candado exclusivo; completada sólo cuando el alta suelta el suyo. Antes del gancho, no hay ninguna.</summary>
        public Task PendingLock => _pendingLock ?? Task.CompletedTask;

        public static async Task<DeadlockRival> OpenAsync(
            string connectionString, BeforeSaveInterceptor interceptor, Setup setup, Guid rivalProjectId)
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            var transaction = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            var rival = new DeadlockRival(connection, transaction);
            await ExecuteOnAsync(connection, transaction, "SET LOCAL deadlock_timeout = '60s'");
            await ExecuteOnAsync(
                connection,
                transaction,
                $"""
                INSERT INTO projects.projects
                    (id, tenant_id, name, status, customer_id, customer_name, quotation_id, quotation_number, responsible_member_id,
                     quoted_scope, version, created_at, updated_at)
                VALUES
                    ('{rivalProjectId}', '{TenantId}', 'Proyecto de la rival', 'Active', '{setup.CustomerId}', 'Verde Esencial S.A.S.',
                     '{setup.Quotation.Id}', '{setup.Quotation.Number}', '{setup.Members.Lead.MembershipId}', NULL, 1, now(), now())
                """);
            var key = CustomerReferenceLock.KeyFor(Guid.Parse(TenantId), setup.CustomerId);
            interceptor.BeforeSave = async () =>
            {
                rival._pendingLock = ExecuteOnAsync(
                    connection, transaction, "SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", key);
                await AdvisoryLockQueue.WaitAsync(connectionString, key, 1, rival._pendingLock);
            };
            return rival;
        }

        public async ValueTask DisposeAsync()
        {
            await Transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>Corre <see cref="BeforeSave"/> una sola vez, en el primer guardado de <c>ProjectsDbContext</c> después de armarlo: ya con la
    /// transacción abierta y el candado compartido del cliente tomado (el alta los toma antes de guardar), y antes de que EF mande los INSERT.</summary>
    private sealed class BeforeSaveInterceptor : SaveChangesInterceptor
    {
        private Func<Task>? _beforeSave;

        public Func<Task>? BeforeSave
        {
            set => _beforeSave = value;
        }

        private Func<DbContext, Task>? _afterSaveFailed;

        /// <summary>Corre una sola vez, cuando el primer guardado falla y antes de que la excepción suba: la transacción del alta sigue
        /// abierta (y con ella sus candados).</summary>
        public Func<DbContext, Task>? AfterSaveFailed
        {
            set => _afterSaveFailed = value;
        }

        public override async Task SaveChangesFailedAsync(
            DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _afterSaveFailed, null) is { } hook)
            {
                await hook(eventData.Context!);
            }
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _beforeSave, null) is { } hook)
            {
                await hook();
            }

            return result;
        }
    }

    private static async Task ExecuteOnAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, string? key = null)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        if (key is not null)
        {
            command.Parameters.AddWithValue("key", key);
        }

        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    // Tarjeta 682, D-2: un interbloqueo real de Postgres al guardar. La rival escribió (sin confirmar) un proyecto de la misma cotización y pide
    // el candado exclusivo del cliente; el alta, que ya tiene el compartido, espera a la fila de la rival en el índice único: cada una espera a
    // la otra. La rival tiene un deadlock_timeout largo, así que Postgres aborta al alta.
    [Fact]
    public async Task ADeadlockWhileCreatingIsAConflictAndNotA500()
    {
        var interceptor = new BeforeSaveInterceptor();
        var (database, factory) = await OpenAsync(
            configureServices: services => services.ConfigureDbContext<ProjectsDbContext>(options => options.AddInterceptors(interceptor)));
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var tenant = Guid.Parse(TenantId);
        await using var rival = await DeadlockRival.OpenAsync(database.GetConnectionString(), interceptor, setup, Guid.CreateVersion7());

        using var response = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId));
        await rival.PendingLock;
        await rival.Transaction.RollbackAsync(TestContext.Current.CancellationToken);

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.PreconditionFailed], response);
        Assert.Equal("concurrency.conflict", (await ProblemOfAsync(response)).Code);
        await using var scope = factory.Services.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .ListAsync(tenant, Project.LiveStatuses, null, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(rows, row => row.QuotationId == setup.Quotation.Id);
    }

    // Hermana de la anterior: la rival, en vez de deshacer, confirma su proyecto. El alta pierde por el interbloqueo y, al releer, ve al ganador:
    // 409 con su id y no el 412. No depende del tiempo: el interceptor suelta la transacción del alta (con ella cae su candado compartido), espera
    // a que la rival obtenga el exclusivo y confirme, y sólo entonces deja que el handler relea.
    [Fact]
    public async Task ADeadlockWhileCreatingWithAWinnerIsAConflictWithItsId()
    {
        var interceptor = new BeforeSaveInterceptor();
        var (database, factory) = await OpenAsync(
            configureServices: services => services.ConfigureDbContext<ProjectsDbContext>(options => options.AddInterceptors(interceptor)));
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var winnerId = Guid.CreateVersion7();
        await using var rival = await DeadlockRival.OpenAsync(database.GetConnectionString(), interceptor, setup, winnerId);
        interceptor.AfterSaveFailed = async context =>
        {
            // El interbloqueo ya abortó al alta; al deshacer su transacción cae el candado compartido y Postgres le da el exclusivo a la rival.
            await context.Database.CurrentTransaction!.RollbackAsync(TestContext.Current.CancellationToken);
            await rival.PendingLock;
            await rival.Transaction.CommitAsync(TestContext.Current.CancellationToken);
        };

        using var response = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId));

        await AssertRaceStatusesAsync(factory, [HttpStatusCode.Conflict], response);
        Assert.Equal("projects.project.quotation_has_project", (await ProblemOfAsync(response)).Code);
        Assert.Equal(winnerId, (await ProblemExtensionAsync(response, "projectId")).GetGuid());
    }

    [Fact]
    public async Task ANotApprovedOrPlanlessQuotationIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        var draft = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        var planless = await CreateQuotationWithPlanAsync(factory, setup.Lead, setup.Members, setup.CustomerId);
        await ExecuteSqlAsync(
            factory,
            $"UPDATE quotations.quotations SET status = 'Approved', project_plan = NULL, project_stage = NULL WHERE id = '{planless.Id}'");

        using var notApproved = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(draft.Id, setup.Members.Lead.MembershipId),
            evidenceFile: "projects_create_quotation_not_approved.json");
        using var withoutPlan = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(planless.Id, setup.Members.Lead.MembershipId));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, notApproved.StatusCode);
        Assert.Equal("projects.project.quotation_not_approved", (await ProblemOfAsync(notApproved)).Code);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, withoutPlan.StatusCode);
        Assert.Equal("projects.project.quotation_not_approved", (await ProblemOfAsync(withoutPlan)).Code);
    }

    [Fact]
    public async Task AResponsibleWithoutWorkNorManageIs422()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);

        using var advisor = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Advisor.MembershipId),
            evidenceFile: "projects_create_responsible_not_eligible.json");
        using var suspended = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Suspended.MembershipId));

        foreach (var response in new[] { advisor, suspended })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("projects.project.responsible_not_eligible", code);
            Assert.Contains("responsibleMemberId", errors.Keys);
        }
    }

    [Fact]
    public async Task TheNameIsRequiredAndCapped()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);

        using var empty = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId, name: string.Empty),
            evidenceFile: "projects_create_name_required.json");
        using var tooLong = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Lead.MembershipId, name: new string('a', 201)));

        foreach (var response in new[] { empty, tooLong })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            var (code, errors) = await ProblemOfAsync(response);
            Assert.Equal("validation.failed", code);
            Assert.Contains("name", errors.Keys);
        }
    }

    // Spec 2026-12-21 (587), paso 4: el formulario desde cotización no tiene campo de cliente, así que el 422 marca el de la cotización (D-1).
    private static async Task AssertCustomerUnavailableOnQuotationAsync(
        QepApiFactory factory, HttpClient manager, ProjectsQuotationSeed.Setup setup, string evidenceFile)
    {
        using var response = await SendAsync(
            manager, HttpMethod.Post, FromQuotation, CreateBody(setup.Quotation.Id, setup.Members.Worker.MembershipId),
            evidenceFile: evidenceFile);

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await BodyAsync(response)}");
        var (code, errors) = await ProblemOfAsync(response);
        Assert.Equal("projects.project.customer_not_found", code);
        Assert.Equal(["quotationId"], errors.Keys);
        Assert.Equal(["El cliente de esta cotización no está disponible."], errors["quotationId"]);
        using var list = await SendAsync(manager, HttpMethod.Get, ProjectsUrl());
        Assert.Equal(0, (await JsonOfAsync(list, HttpStatusCode.OK)).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task AQuotationWhoseCustomerNoLongerExistsIs422OnTheQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        await ExecuteSqlAsync(factory, $"DELETE FROM customers.customers WHERE id = '{setup.CustomerId}'");

        await AssertCustomerUnavailableOnQuotationAsync(factory, manager, setup, "projects_from_quotation_customer_gone.json");
    }

    [Fact]
    public async Task AQuotationWhoseCustomerIsInactiveIs422OnTheQuotation()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var deactivated = await SendAsync(
            setup.Lead, HttpMethod.Post, $"/api/v1/tenants/{TenantId}/customers/{setup.CustomerId}/deactivate");
        Assert.True(deactivated.IsSuccessStatusCode, await BodyAsync(deactivated));

        await AssertCustomerUnavailableOnQuotationAsync(factory, manager, setup, "projects_from_quotation_customer_inactive.json");
    }

    [Fact]
    public async Task CreatingNeedsProjectsManage()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Post, FromQuotation, CreateBody(Guid.CreateVersion7(), Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
