using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Hr.Application;
using Modules.Payroll.Application;
using Modules.Payroll.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Testcontainers.PostgreSql;
using static Modules.Payroll.IntegrationTests.PayrollApiHarness;

namespace Modules.Payroll.IntegrationTests;

/// <summary>
/// Una base para toda una clase de pruebas, con el reloj del tenant movible. Cada prueba trabaja en su propio tenant
/// (<see cref="PayrollApiSeeds.NewTenantAsync"/>), así que no se estorban. El reloj arranca en 2026-11-10 10:00 en Bogotá.
/// <see cref="StripAssignmentsOf"/> hace que el directorio de Hr responda sin cargos para un empleado (un bloqueado que por la API
/// de Hr no se puede producir).
/// </summary>
public class PayrollApiFixture : IAsyncLifetime
{
    public static readonly DateTimeOffset DefaultNow = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

    private PostgreSqlContainer? _database;

    internal MutableTenantClock Clock { get; } = new(DefaultNow);

    internal QepApiFactory Factory { get; private set; } = null!;

    /// <summary>El tenant que hace de operador de la plataforma en esta base; nulo = ninguno. Lo fija una subclase.</summary>
    protected virtual Guid? OperatorTenant => null;

    /// <summary>Servicios que una subclase agrega al host, después de los de este fixture.</summary>
    protected virtual void ConfigureExtraServices(IServiceCollection services)
    {
    }

    /// <summary>El empleado al que el directorio le quita los cargos; nulo = ninguno.</summary>
    internal Guid? StripAssignmentsOf { get; set; }

    /// <summary>El puerto del Soporte de la incapacidad en memoria: estas pruebas no dependen de Storage.</summary>
    internal FakeLeaveAttachmentStore Attachments { get; } = new();

    public async ValueTask InitializeAsync()
    {
        _database = await StartDatabaseAsync();
        var clock = Clock;
        var attachments = Attachments;
        Factory = new QepApiFactory(_database.GetConnectionString(), services =>
        {
            services.RemoveAll<ITenantClock>();
            services.AddSingleton<ITenantClock>(clock);
            services.RemoveAll<ILeaveAttachmentStore>();
            services.AddSingleton<ILeaveAttachmentStore>(attachments);

            // Decora el adaptador real: la prueba de un bloqueado quita los cargos de un empleado sin tocar Hr.
            var original = services.Single(descriptor => descriptor.ServiceType == typeof(IPayrollHrDirectory));
            services.Remove(original);
            services.AddScoped<IPayrollHrDirectory>(provider => new StrippingHrDirectory(
                (IPayrollHrDirectory)ActivatorUtilities.CreateInstance(provider, original.ImplementationType!),
                () => StripAssignmentsOf));
            ConfigureExtraServices(services);
        }, OperatorTenant);
    }

    public async ValueTask DisposeAsync()
    {
        Factory?.Dispose();
        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    private sealed class StrippingHrDirectory(IPayrollHrDirectory inner, Func<Guid?> stripped) : IPayrollHrDirectory
    {
        public Task<IReadOnlyList<PayrollCompanyRef>> ListActiveCompaniesAsync(Guid tenantId, CancellationToken cancellationToken) =>
            inner.ListActiveCompaniesAsync(tenantId, cancellationToken);

        public Task<PayrollCompanyRef?> FindCompanyAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
            inner.FindCompanyAsync(tenantId, companyId, cancellationToken);

        public async Task<IReadOnlyList<HrEmployeeSource>> ListEmployeesAsync(
            Guid tenantId, Guid companyId, DateOnly periodStart, DateOnly periodEnd, CancellationToken cancellationToken)
        {
            var employees = await inner.ListEmployeesAsync(tenantId, companyId, periodStart, periodEnd, cancellationToken);
            return stripped() is not { } employeeId
                ? employees
                : employees
                    .Select(employee => employee.EmployeeId != employeeId
                        ? employee
                        : employee with
                        {
                            Contracts = employee.Contracts.Select(contract => contract with { Assignments = [] }).ToList(),
                        })
                    .ToList();
        }

        public Task<HrEmployeeContracts?> FindEmployeeContractsAsync(
            Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
            inner.FindEmployeeContractsAsync(tenantId, employeeId, cancellationToken);

        public Task<HrEmployeeContracts?> FindEmployeeContractsByMemberAsync(
            Guid tenantId, Guid memberId, CancellationToken cancellationToken) =>
            inner.FindEmployeeContractsByMemberAsync(tenantId, memberId, cancellationToken);

        public Task<Guid?> FindEmployeeMemberIdAsync(Guid tenantId, Guid employeeId, CancellationToken cancellationToken) =>
            inner.FindEmployeeMemberIdAsync(tenantId, employeeId, cancellationToken);

        public Task<IReadOnlyList<HrEmployeeName>> ListEmployeeNamesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken) =>
            inner.ListEmployeeNamesAsync(tenantId, employeeIds, cancellationToken);

        public Task<IReadOnlyList<HrPaymentSource>> ListPaymentsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken) =>
            inner.ListPaymentsAsync(tenantId, employeeIds, cancellationToken);
    }
}

/// <summary>Un tenant de prueba con sus clientes: <see cref="Payroll"/> puede todo en el módulo y <see cref="Admin"/> sólo gestiona empresas.</summary>
internal sealed class PayrollTenant(PayrollApiFixture fixture, string idText, HttpClient payroll, HttpClient admin) : IDisposable
{
    public PayrollApiFixture Fixture { get; } = fixture;

    public string IdText { get; } = idText;

    public Guid Id { get; } = Guid.Parse(idText);

    /// <summary>Los cuatro permisos de nómina y los cinco de Hr.</summary>
    public HttpClient Payroll { get; } = payroll;

    public HttpClient Admin { get; } = admin;

    public string Url => PayrollUrl(IdText);

    public string HrBase => HrUrl(IdText);

    /// <summary>Un cliente del mismo tenant con sólo los permisos pedidos.</summary>
    public HttpClient Client(params string[] permissions) => CreateClient(Fixture.Factory, SubjectId, IdText, permissions);

    public void Dispose()
    {
        Payroll.Dispose();
        Admin.Dispose();
    }
}

/// <summary>
/// La escena de las solicitudes del empleado: una empleada vinculada a su membresía y contratada en la compañía del setup, con el
/// reloj en el 2026-12-13 (domingo, 10:00 en Bogotá). <see cref="Employee"/> sólo tiene <c>payroll.request.own</c>.
/// </summary>
internal sealed record LeaveScene(PayrollTenant Tenant, SeededSetup Setup, Guid EmployeeId, Guid ContractId, HttpClient Employee)
    : IDisposable
{
    public string Url => $"{Tenant.Url}/my/requests";

    public void Dispose()
    {
        Employee.Dispose();
        Tenant.Dispose();
    }
}

/// <summary>Una empresa con su sede y su centro de trabajo, dados de alta por la API de Hr.</summary>
internal sealed record SeededCompany(CompanyRef Company, Guid SiteId, Guid WorkplaceId);

/// <summary>La configuración mínima de Hr para dar de alta: empresa, sede «Principal», centro «Bodega», área «Operaciones» y cargo «Analista».</summary>
internal sealed record SeededSetup(CompanyRef Company, Guid SiteId, Guid WorkplaceId, Guid AreaId, Guid PositionId);

internal static class PayrollApiSeeds
{
    // El contador es el último grupo completo del id (x12): con dos dígitos, pasado 0xff el Guid
    // quedaba con un dígito de más. Arranca en 0x1000 para no chocar con los ids fijos del harness
    // (…01, …02, …f0, …fe, …ff). El slug del tenant sale de ese grupo.
    private static int _tenantCounter = 0x1000;

    public static readonly DateTimeOffset ThirteenthOfDecember = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    public static async Task<LeaveScene> NewLeaveSceneAsync(
        PayrollApiFixture fixture, string startDate = "2025-06-13", string contractType = "Employee")
    {
        var tenant = await NewTenantAsync(fixture);
        var setup = await SeedSetupAsync(tenant);
        fixture.Clock.UtcNow = ThirteenthOfDecember;
        var linked = await HireLinkedAsync(
            tenant,
            HireBody(setup, contractType: contractType, startDate: startDate, restDays: ["Saturday", "Sunday"]));
        return new LeaveScene(
            tenant, setup, linked.EmployeeId, linked.ContractId,
            CreateClient(fixture.Factory, linked.SubjectId, tenant.IdText, PayrollPermissions.RequestOwn));
    }

    public static readonly string[] AllPermissions =
    [
        PayrollPermissions.PeriodRead, PayrollPermissions.PeriodManage, PayrollPermissions.PeriodApprove,
        PayrollPermissions.SettingsManage,
        HrPermissions.EmployeeRead, HrPermissions.EmployeeManage, HrPermissions.ContractRead, HrPermissions.ContractManage,
        HrPermissions.SettingsManage,
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Un tenant nuevo, con el reloj en <see cref="PayrollApiFixture.DefaultNow"/>.</summary>
    public static async Task<PayrollTenant> NewTenantAsync(PayrollApiFixture fixture, IEnumerable<TenantModuleKey>? modules = null)
    {
        fixture.Clock.UtcNow = PayrollApiFixture.DefaultNow;
        fixture.StripAssignmentsOf = null;
        var idText = $"01900000-0000-7000-8000-{Interlocked.Increment(ref _tenantCounter):x12}";
        await SeedTenantAsync(fixture.Factory, idText, modules);
        var payroll = CreateClient(fixture.Factory, SubjectId, idText, AllPermissions);
        var admin = CreateClient(fixture.Factory, SubjectId, idText, "companies.company.read", "companies.company.manage");
        return new PayrollTenant(fixture, idText, payroll, admin);
    }

    public static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await BodyAsync(response));
        return document.RootElement.Clone();
    }

    public static async Task<JsonElement> CreatedAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    public static async Task<HttpResponseMessage> PutAsync(HttpClient client, string url, object body, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, Ct);
    }

    /// <summary>Un <c>POST</c> sin cuerpo, con <c>If-Match</c> opcional.</summary>
    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, string? ifMatch, object? body = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request, Ct);
    }

    public static string CodeOf(JsonElement problem) => problem.GetProperty("code").GetString()!;

    public static bool HasError(JsonElement problem, string key) =>
        problem.TryGetProperty("errors", out var errors) && errors.TryGetProperty(key, out _);

    /// <summary>Una empresa con su sede y su centro: lo que el alta de Hr necesita para un lugar de trabajo.</summary>
    public static async Task<SeededCompany> SeedCompanyAsync(
        PayrollTenant tenant, string companyName, string siteName, string workplaceName, string riskClass = "III",
        string? taxId = null, object[]? bankAccounts = null)
    {
        var company = await CreateCompanyAsync(tenant.Admin, tenant.Id, companyName, taxId, bankAccounts);
        var site = await CreatedAsync(
            tenant.Payroll, $"{tenant.HrBase}/sites",
            new { companyId = company.Id, name = siteName, address = (string?)null, cityId = (Guid?)null, compensationFund = "COMFAMA" });
        var siteId = site.GetProperty("id").GetGuid();
        var workplace = await CreatedAsync(
            tenant.Payroll, $"{tenant.HrBase}/workplaces", new { name = workplaceName, siteId, ciiuCode = "4711", riskClass, highRiskPension = false });
        return new SeededCompany(company, siteId, workplace.GetProperty("id").GetGuid());
    }

    /// <summary>Empresa «Comercializadora QEP S.A.S.», sede «Principal», centro «Bodega», área «Operaciones» y cargo «Analista».</summary>
    public static async Task<SeededSetup> SeedSetupAsync(PayrollTenant tenant)
    {
        var first = await SeedCompanyAsync(tenant, "Comercializadora QEP S.A.S.", "Principal", "Bodega");
        var area = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/areas", new { name = "Operaciones" });
        var position = await CreatedAsync(tenant.Payroll, $"{tenant.HrBase}/positions", new { name = "Analista" });
        return new SeededSetup(first.Company, first.SiteId, first.WorkplaceId, area.GetProperty("id").GetGuid(), position.GetProperty("id").GetGuid());
    }

    /// <summary>Otra empresa con su sede «Norte» y su centro «Planta».</summary>
    public static Task<SeededCompany> SeedSecondCompanyAsync(PayrollTenant tenant) =>
        SeedCompanyAsync(tenant, "Servicios del Norte S.A.S.", "Norte", "Planta");

    /// <summary>
    /// El cuerpo de un alta (<c>POST /hr/employees</c>): esa empresa, <c>Employee</c>, <c>Indefinite</c>, <c>Monthly</c>, desde
    /// 2026-01-15, 2 500 000 y documento <c>CC</c>. Un diccionario: cada prueba cambia lo suyo.
    /// </summary>
    public static Dictionary<string, object?> HireBody(
        SeededSetup setup,
        Guid? companyId = null,
        string contractType = "Employee",
        string duration = "Indefinite",
        string salaryType = "Monthly",
        string startDate = "2026-01-15",
        string? endDate = null,
        decimal amount = 2_500_000m,
        string documentNumber = "1020304050",
        bool foreignPensionExempt = false,
        Guid? workplaceId = null,
        string firstName = "Ana",
        string lastName = "Pérez",
        string[]? restDays = null) => new()
        {
            ["firstName"] = firstName,
            ["lastName"] = lastName,
            ["documentType"] = "CC",
            ["documentNumber"] = documentNumber,
            ["country"] = null,
            ["foreignPensionExempt"] = foreignPensionExempt,
            ["restDays"] = restDays,
            ["cityId"] = null,
            ["memberId"] = null,
            ["payment"] = null,
            ["contract"] = new Dictionary<string, object?>
            {
                ["contract"] = new Dictionary<string, object?>
                {
                    ["companyId"] = companyId ?? setup.Company.Id,
                    ["contractType"] = contractType,
                    ["duration"] = duration,
                    ["salaryType"] = salaryType,
                    ["startDate"] = startDate,
                    ["endDate"] = endDate,
                    ["documentFileId"] = null,
                },
                ["salary"] = new Dictionary<string, object?>
                {
                    ["amount"] = amount,
                    ["teleworker"] = false,
                    ["acknowledgeBelowMinimum"] = false,
                },
                ["assignment"] = new Dictionary<string, object?>
                {
                    ["positionId"] = setup.PositionId,
                    ["areaId"] = setup.AreaId,
                    ["workplaceId"] = workplaceId ?? setup.WorkplaceId,
                },
            },
        };

    /// <summary>Da de alta por <c>POST /hr/employees</c> y espera 201: devuelve el <c>EmployeeDetailDto</c>.</summary>
    public static async Task<JsonElement> HireAsync(PayrollTenant tenant, Dictionary<string, object?> body)
    {
        var response = await tenant.Payroll.PostAsJsonAsync($"{tenant.HrBase}/employees", body, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await BodyAsync(response));
        return await JsonOfAsync(response);
    }

    public static Task<JsonElement> HireAsync(PayrollTenant tenant, SeededSetup setup, string documentNumber = "1020304050") =>
        HireAsync(tenant, HireBody(setup, documentNumber: documentNumber));

    /// <summary>
    /// Los dos porcentajes de incapacidad que el operador carga por la consola: ninguna migración los siembra (R-1 del spec
    /// 2026-12-03). La tabla es global a la base de la clase; repetirlo no hace nada.
    /// </summary>
    public static Task SeedIllnessRatesAsync(PayrollApiFixture fixture) => ChangeLegalValuesAsync(
        fixture,
        """
        INSERT INTO hr.legal_parameters (key, effective_from, value)
        VALUES ('GeneralIllnessFirst90DaysRate', '2025-01-01', 0.6667), ('GeneralIllnessAfter90DaysRate', '2025-01-01', 0.5)
        ON CONFLICT DO NOTHING
        """);

    /// <summary>Una conexión abierta a la base del host, para sembrar o leer lo que la API no expone.</summary>
    public static async Task<NpgsqlConnection> OpenConnectionAsync(PayrollApiFixture fixture)
    {
        var connectionString = fixture.Factory.Services.GetRequiredService<IConfiguration>().GetConnectionString("QepDatabase")!;
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    // The 2027 values are a copy of the ones in force from 2026-01-01. Whoever loads them removes them in finally.
    public static Task LoadValuesOf2027Async(PayrollApiFixture fixture) => ChangeLegalValuesAsync(
        fixture,
        """
        INSERT INTO hr.legal_parameters (key, effective_from, value)
        SELECT key, DATE '2027-01-01', value FROM hr.legal_parameters WHERE effective_from = DATE '2026-01-01';
        INSERT INTO hr.legal_parameter_brackets (key, effective_from, lower_bound, upper_bound, rate)
        SELECT key, DATE '2027-01-01', lower_bound, upper_bound, rate
        FROM hr.legal_parameter_brackets WHERE effective_from = DATE '2026-01-01';
        """);

    public static Task RemoveValuesOf2027Async(PayrollApiFixture fixture) => ChangeLegalValuesAsync(
        fixture,
        """
        DELETE FROM hr.legal_parameters WHERE effective_from = DATE '2027-01-01';
        DELETE FROM hr.legal_parameter_brackets WHERE effective_from = DATE '2027-01-01';
        """);

    /// <summary>
    /// What another request has in flight: a period sent to the open transaction of <paramref name="provider"/>'s unit of work, not
    /// committed yet. Returns its id.
    /// </summary>
    public static async Task<Guid> FlushPeriodAsync(
        IServiceProvider provider, Guid tenantId, Guid companyId, (DateOnly Start, DateOnly End, PayrollHalf Half) quincena)
    {
        var period = PayrollPeriod.Open(
            PayrollPeriodId.New(), tenantId, companyId, quincena,
            new PayrollActor(Guid.Parse(SubjectId), "Ana Gómez"), PayrollApiFixture.DefaultNow);
        provider.GetRequiredService<IPayrollPeriodRepository>().Add(period);
        await provider.GetRequiredService<IPayrollUnitOfWork>().FlushAsync(Ct);
        return period.Id.Value;
    }

    /// <summary>The request's INSERT waits on the unique index for the other transaction; if it finishes first, there was no race to test.</summary>
    public static Task WaitUntilAnInsertWaitsOnTheOtherTransactionAsync(PayrollApiFixture fixture, Task pending) =>
        WaitUntilBlockedAsync(
            fixture, pending, "The request", "the other transaction",
            """
            SELECT count(*) FROM pg_locks l
            JOIN pg_stat_activity a ON a.pid = l.pid
            WHERE l.locktype = 'transactionid' AND NOT l.granted
                AND a.datname = current_database() AND a.query LIKE '%INSERT INTO payroll.periods (%'
            """);

    /// <summary>
    /// Changes legal values by hand (the legal tables, or a period's legal photo). The legal tables are global to the class's
    /// database, so whoever changes them for one test removes the change in <c>finally</c>.
    /// </summary>
    public static async Task ChangeLegalValuesAsync(PayrollApiFixture fixture, string sql)
    {
        await using var connection = await OpenConnectionAsync(fixture);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);

        // The pod's cache (area off, 60 s) does not see rows written by hand: without this a test can pass without seeing them.
        await fixture.Factory.Services.GetRequiredService<ILegalParameterCacheVersion>().BumpAsync(Ct);
    }

    /// <summary>
    /// Waits until some backend is blocked, as <paramref name="probeSql"/> counts it. If <paramref name="pending"/> finishes first it
    /// never waited, and the test fails saying so.
    /// </summary>
    /// <param name="request">Who is expected to wait, for the failure messages.</param>
    /// <param name="awaited">What it is expected to wait on, for the failure messages.</param>
    public static async Task WaitUntilBlockedAsync(
        PayrollApiFixture fixture, Task pending, string request, string awaited, string probeSql,
        params (string Name, object Value)[] parameters)
    {
        await using var probe = await OpenConnectionAsync(fixture);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            Assert.False(pending.IsCompleted, $"{request} finished without waiting for {awaited}.");
            await using var command = new NpgsqlCommand(probeSql, probe);
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            await Task.Delay(50, Ct);
        }

        Assert.Fail($"{request} never waited on {awaited}.");
    }

    public static Guid EmployeeIdOf(JsonElement detail) => detail.GetProperty("employee").GetProperty("id").GetGuid();

    /// <summary>Un miembro del tenant, sin ficha («Ana Pérez» si no se dice otro nombre). Devuelve la membresía y el sujeto con el
    /// que llama.</summary>
    public static async Task<(Guid MemberId, string SubjectId)> SeedEmployeeMemberAsync(
        PayrollApiFixture fixture, PayrollTenant tenant, string alias, string displayName = "Ana Pérez")
    {
        var memberId = await SeedMemberAsync(
            fixture.Factory, $"{alias}-{tenant.IdText[^12..]}@example.com", displayName, "admin", tenantId: tenant.IdText);
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var userId = await tenancy.Memberships
            .Where(membership => membership.Id == new MembershipId(memberId))
            .Select(membership => membership.UserId)
            .SingleAsync(Ct);
        return (memberId, userId.ToString());
    }

    /// <summary>Contrata con la ficha ya vinculada a un miembro nuevo (<c>memberId</c> del cuerpo).</summary>
    public static async Task<LinkedEmployee> HireLinkedAsync(
        PayrollTenant tenant, Dictionary<string, object?> body, string alias = "empleada")
    {
        var (memberId, subjectId) = await SeedEmployeeMemberAsync(tenant.Fixture, tenant, alias);
        body["memberId"] = memberId;
        var hired = await HireAsync(tenant, body);
        return new LinkedEmployee(EmployeeIdOf(hired), hired.GetProperty("contract").GetProperty("id").GetGuid(), subjectId);
    }
}

/// <summary>Una ficha contratada y vinculada: <see cref="SubjectId"/> es quien llama a las rutas <c>/my/*</c>.</summary>
internal sealed record LinkedEmployee(Guid EmployeeId, Guid ContractId, string SubjectId);
