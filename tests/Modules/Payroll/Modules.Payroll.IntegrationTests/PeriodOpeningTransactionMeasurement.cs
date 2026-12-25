using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Companies.Infrastructure.Persistence;
using Modules.Hr.Infrastructure.Persistence;
using Modules.Identity.Infrastructure.Persistence;
using Modules.Payroll.Infrastructure.Persistence;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Payroll.IntegrationTests.PayrollApiSeeds;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Card 763 (spec 2026-12-24): cuánto dura la transacción de abrir una quincena en una compañía con 300 empleados y 120 quincenas.
/// <b>No corre en la suite ni en el gate</b>: se enciende con <c>QEP_PAYROLL_MEASURE=1</c> y se corre filtrado por nombre:
/// <code>
/// $env:QEP_PAYROLL_MEASURE = "1"
/// dotnet test tests/Modules/Payroll/Modules.Payroll.IntegrationTests --filter "FullyQualifiedName~PeriodOpeningTransactionMeasurement" --logger "console;verbosity=detailed"
/// </code>
/// Sin umbral de tiempo: sólo afirma que la escena es la esperada e imprime los números. La escena no tiene vacaciones, ausencias ni
/// capturas, y las dos primeras suman consultas por empleado.
/// </summary>
public sealed class PeriodOpeningTransactionMeasurement
{
    private const string Off = "Arnés de medición (card 763): se enciende con QEP_PAYROLL_MEASURE=1.";

    private const int Employees = 300;
    private const int RecurringEmployees = 60;
    private const int SavedPeriods = 120;
    private const int Repetitions = 3;

    // Supuesto conservador de ida y vuelta a una base del mismo clúster detrás del pooler; no es una medida.
    private const double RoundTripMilliseconds = 2;

    private static readonly Guid OtherIncome = Guid.Parse("00000000-0000-0000-0002-000000000004");

    public static bool Enabled => Environment.GetEnvironmentVariable("QEP_PAYROLL_MEASURE") == "1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scene(PayrollTenant Tenant, Guid CompanyId, Guid EmployeeId);

    private sealed record Sample(double Transaction, int Commands, double Request);

    [Fact(Skip = Off, SkipUnless = nameof(Enabled))]
    public async Task MeasureTheOpeningTransaction()
    {
        await using var fixture = new MeasurementFixture();
        await fixture.InitializeAsync();
        await SayCommandTimeoutAsync(fixture);

        var seeding = Stopwatch.StartNew();
        var scene = await SeedAsync(fixture);
        using var tenant = scene.Tenant;
        Say($"Siembra: {Number(seeding.Elapsed.TotalSeconds)} s");

        var a = await MeasureCaseAsync(fixture, scene, "A, al día", new DateOnly(2026, 10, 1));
        var b = await MeasureCaseAsync(fixture, scene, "B, un año liquidando sin aprobar", new DateOnly(2025, 11, 1));
        Say($"Costo por quincena liquidada, (B − A) / 22 sobre T máximo: {Number((b - a) / 22)} ms");
    }

    private static void Say(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);

    private static string Number(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static async Task SayCommandTimeoutAsync(PayrollApiFixture fixture)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PayrollDbContext>().Database;
        await using var command = database.GetDbConnection().CreateCommand();
        Say($"CommandTimeout: EF {database.GetCommandTimeout()?.ToString(CultureInfo.InvariantCulture) ?? "sin fijar"}, "
            + $"Npgsql {command.CommandTimeout} s");
    }

    // La API crea un original de cada cosa y SQL lo clona: el JSON guardado es el del motor.
    private static async Task<Scene> SeedAsync(MeasurementFixture fixture)
    {
        var tenant = await NewTenantAsync(fixture);
        var setup = await SeedSetupAsync(tenant);
        var companyId = setup.Company.Id;
        var employeeId = EmployeeIdOf(await HireAsync(tenant, HireBody(setup, startDate: "2021-01-15")));
        var recurring = await tenant.Payroll.PostAsJsonAsync(
            $"{tenant.Url}/companies/{companyId}/employees/{employeeId}/recurring-concepts",
            new { conceptId = OtherIncome, mode = "Fixed", amount = 100_000m, salaryConstitutive = false, cap = (decimal?)null },
            Ct);
        Assert.True(recurring.StatusCode == HttpStatusCode.Created, await PayrollApiHarness.BodyAsync(recurring));
        var scene = new Scene(tenant, companyId, employeeId);

        await using var connection = await OpenConnectionAsync(fixture);
        await ExecuteAsync(
            connection,
            $"""
            CREATE TEMP TABLE clones AS
            SELECT g AS n, gen_random_uuid() AS employee_id, gen_random_uuid() AS contract_id
            FROM generate_series(1, {Employees - 1}) AS g;
            """);
        await ExecuteAsync(
            connection,
            """
            INSERT INTO hr.employees
            SELECT r.* FROM hr.employees e
            CROSS JOIN clones c
            CROSS JOIN LATERAL jsonb_populate_record(
                e, jsonb_build_object('id', c.employee_id, 'document_number', (3000000000 + c.n)::text)) r
            WHERE e.id = @employee;

            INSERT INTO hr.employment_contracts
            SELECT r.* FROM hr.employment_contracts k
            CROSS JOIN clones c
            CROSS JOIN LATERAL jsonb_populate_record(k, jsonb_build_object('id', c.contract_id, 'employee_id', c.employee_id)) r
            WHERE k.employee_id = @employee;

            INSERT INTO hr.salary_records
            SELECT r.* FROM hr.salary_records s
            JOIN hr.employment_contracts k ON k.id = s.contract_id AND k.employee_id = @employee
            CROSS JOIN clones c
            CROSS JOIN LATERAL jsonb_populate_record(s, jsonb_build_object('id', gen_random_uuid(), 'contract_id', c.contract_id)) r;

            INSERT INTO hr.assignment_records
            SELECT r.* FROM hr.assignment_records s
            JOIN hr.employment_contracts k ON k.id = s.contract_id AND k.employee_id = @employee
            CROSS JOIN clones c
            CROSS JOIN LATERAL jsonb_populate_record(s, jsonb_build_object('id', gen_random_uuid(), 'contract_id', c.contract_id)) r;
            """,
            ("employee", employeeId));
        await ExecuteAsync(
            connection,
            $"""
            INSERT INTO payroll.recurring_concepts
            SELECT r.* FROM payroll.recurring_concepts x
            JOIN clones c ON c.n < {RecurringEmployees}
            CROSS JOIN LATERAL jsonb_populate_record(x, jsonb_build_object('id', gen_random_uuid(), 'employee_id', c.employee_id)) r
            WHERE x.employee_id = @employee;
            """,
            ("employee", employeeId));

        // Las dos quincenas de octubre las abre y liquida la API, con los 300.
        fixture.Clock.UtcNow = new DateTimeOffset(2026, 10, 10, 15, 0, 0, TimeSpan.Zero);
        await OpenAndLiquidateAsync(scene, "2026-10-01");
        fixture.Clock.UtcNow = new DateTimeOffset(2026, 10, 20, 15, 0, 0, TimeSpan.Zero);
        await OpenAndLiquidateAsync(scene, "2026-10-16");
        fixture.Clock.UtcNow = PayrollApiFixture.DefaultNow;

        await ExecuteAsync(
            connection,
            """
            INSERT INTO payroll.periods
            SELECT r.* FROM payroll.periods p
            CROSS JOIN generate_series(timestamp '2021-11-01', timestamp '2026-09-01', interval '1 month') AS m
            CROSS JOIN LATERAL jsonb_populate_record(p, jsonb_build_object(
                'id', gen_random_uuid(),
                'start_date', (m + make_interval(days => extract(day FROM p.start_date)::int - 1))::date,
                'end_date', (CASE WHEN p.half = 'First' THEN m + interval '14 days' ELSE m + interval '1 month - 1 day' END)::date)) r
            WHERE p.company_id = @company;
            """,
            ("company", companyId));
        await ExecuteAsync(
            connection,
            """
            INSERT INTO payroll.employee_results
            SELECT r.* FROM payroll.periods source
            JOIN payroll.employee_results e ON e.period_id = source.id
            JOIN payroll.periods target
                ON target.company_id = source.company_id AND target.half = source.half AND target.start_date < DATE '2026-10-01'
            CROSS JOIN LATERAL jsonb_populate_record(e, jsonb_build_object('id', gen_random_uuid(), 'period_id', target.id)) r
            WHERE source.company_id = @company AND source.start_date >= DATE '2026-10-01';
            """,
            ("company", companyId));

        Say($"Escena: {await CountAsync(connection, "SELECT count(*) FROM payroll.periods")} quincenas, "
            + $"{await CountAsync(connection, "SELECT count(*) FROM hr.employees")} empleados, "
            + $"{await CountAsync(connection, "SELECT count(*) FROM payroll.recurring_concepts WHERE active AND cap IS NULL")} recurrentes, "
            + $"{await CountAsync(connection, "SELECT count(*) FROM payroll.employee_results")} resultados");
        return scene;
    }

    private static async Task OpenAndLiquidateAsync(Scene scene, string startDate)
    {
        var tenant = scene.Tenant;
        var list = await EnsureAsync(scene);
        var period = list.GetProperty("items").EnumerateArray().Single(item => item.GetProperty("startDate").GetString() == startDate);
        var liquidated = await PostAsync(
            tenant.Payroll, $"{tenant.Url}/periods/{period.GetProperty("id").GetGuid()}/liquidate",
            $"\"{period.GetProperty("version").GetInt64()}\"", new { confirmNoAbsences = true });
        Assert.True(liquidated.StatusCode == HttpStatusCode.OK, await PayrollApiHarness.BodyAsync(liquidated));
    }

    private static async Task<JsonElement> EnsureAsync(Scene scene)
    {
        var response = await scene.Tenant.Payroll.PostAsync(
            $"{scene.Tenant.Url}/companies/{scene.CompanyId}/periods/ensure-current", null, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await PayrollApiHarness.BodyAsync(response));
        return await JsonOfAsync(response);
    }

    /// <summary>Una repetición de calentamiento, que se descarta, y tres medidas. Devuelve el T máximo en milisegundos.</summary>
    private static async Task<double> MeasureCaseAsync(MeasurementFixture fixture, Scene scene, string name, DateOnly liquidatedSince)
    {
        await using var connection = await OpenConnectionAsync(fixture);
        await ExecuteAsync(
            connection,
            "UPDATE payroll.periods SET status = CASE WHEN start_date >= @since THEN 'Liquidated' ELSE 'Closed' END "
            + "WHERE company_id = @company",
            ("since", liquidatedSince), ("company", scene.CompanyId));
        await ExecuteAsync(
            connection,
            "ANALYZE hr.employees, hr.employment_contracts, hr.salary_records, hr.assignment_records, "
            + "payroll.periods, payroll.employee_results, payroll.recurring_concepts");
        Say($"Caso {name}: "
            + $"{await CountAsync(connection, "SELECT count(*) FROM payroll.periods WHERE status = 'Liquidated'")} liquidadas, "
            + $"{await CountAsync(connection, "SELECT count(*) FROM payroll.periods WHERE status = 'Closed'")} cerradas");

        var samples = new List<Sample>(Repetitions);
        for (var repetition = 0; repetition <= Repetitions; repetition++)
        {
            fixture.Probe.Reset();
            var request = Stopwatch.StartNew();
            var list = await EnsureAsync(scene);
            request.Stop();

            var items = list.GetProperty("items").EnumerateArray().ToList();
            Assert.Equal(SavedPeriods + 1, items.Count);
            var opened = items.Single(item => item.GetProperty("startDate").GetString() == "2026-11-01");
            Assert.Equal(Employees, opened.GetProperty("employeeCount").GetInt32());
            // Sin exactamente una transacción confirmada, T no es el lapso que se quiere medir.
            Assert.Equal(1, fixture.Probe.Committed);

            var sample = new Sample(fixture.Probe.Elapsed.TotalMilliseconds, fixture.Probe.Commands, request.Elapsed.TotalMilliseconds);
            var label = repetition == 0 ? "calentamiento (se descarta)" : $"repetición {repetition}";
            Say($"  {label}: T = {Number(sample.Transaction)} ms, N = {sample.Commands}, petición = {Number(sample.Request)} ms");
            if (repetition > 0)
            {
                samples.Add(sample);
            }

            await ExecuteAsync(
                connection, "DELETE FROM payroll.periods WHERE company_id = @company AND start_date = DATE '2026-11-01'",
                ("company", scene.CompanyId));
        }

        var maximum = samples.Max(sample => sample.Transaction);
        var commands = samples.Max(sample => sample.Commands);
        Say($"  {name}: T máximo = {Number(maximum)} ms, N = {commands}, "
            + $"T proyectado = {Number(maximum + commands * RoundTripMilliseconds)} ms");
        return maximum;
    }

    private static async Task<NpgsqlConnection> OpenConnectionAsync(PayrollApiFixture fixture)
    {
        var connectionString = fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 600 };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private sealed class MeasurementFixture : PayrollApiFixture
    {
        public OpeningTransactionProbe Probe { get; } = new();

        protected override void ConfigureExtraServices(IServiceCollection services)
        {
            services.ConfigureDbContext<PayrollDbContext>(options => options.AddInterceptors(Probe));
            services.ConfigureDbContext<HrDbContext>(options => options.AddInterceptors(Probe));
            services.ConfigureDbContext<CompaniesDbContext>(options => options.AddInterceptors(Probe));
            services.ConfigureDbContext<TenancyDbContext>(options => options.AddInterceptors(Probe));
            services.ConfigureDbContext<IdentityDbContext>(options => options.AddInterceptors(Probe));
        }
    }

    /// <summary>
    /// El lapso de la transacción de <see cref="PayrollDbContext"/> (T) y los comandos de los cinco contextos mientras está abierta (N).
    /// Sólo cuenta lo que corre dentro de una petición HTTP, para no sumar los workers del host.
    /// </summary>
    private sealed class OpeningTransactionProbe : DbCommandInterceptor, IDbTransactionInterceptor
    {
        private readonly HttpContextAccessor _http = new();
        private long _started;
        private volatile bool _open;
        private int _commands;

        public TimeSpan Elapsed { get; private set; }

        public int Committed { get; private set; }

        public int Commands => _commands;

        public void Reset()
        {
            _open = false;
            _commands = 0;
            Elapsed = TimeSpan.Zero;
            Committed = 0;
        }

        public ValueTask<DbTransaction> TransactionStartedAsync(
            DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            if (IsMeasured(eventData.Context))
            {
                _started = Stopwatch.GetTimestamp();
                _open = true;
            }

            return ValueTask.FromResult(result);
        }

        public Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (IsMeasured(eventData.Context))
            {
                Elapsed = Stopwatch.GetElapsedTime(_started);
                _open = false;
                Committed++;
            }

            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count();
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count();
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result,
            CancellationToken cancellationToken = default)
        {
            Count();
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count();
            return result;
        }

        public override InterceptionResult<int> NonQueryExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Count();
            return result;
        }

        public override InterceptionResult<object> ScalarExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
        {
            Count();
            return result;
        }

        private bool IsMeasured(DbContext? context) => context is PayrollDbContext && _http.HttpContext is not null;

        private void Count()
        {
            if (_open && _http.HttpContext is not null)
            {
                Interlocked.Increment(ref _commands);
            }
        }
    }
}
