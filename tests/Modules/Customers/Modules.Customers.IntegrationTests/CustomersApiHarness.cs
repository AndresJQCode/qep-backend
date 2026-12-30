using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Modules.Customers.Application;
using Modules.Customers.Infrastructure.Persistence;
using Modules.Geography.Infrastructure.Persistence;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using Qep.Testing;
using Testcontainers.PostgreSql;

// Las clases comparten un servidor de Postgres (ver StartServerAsync): este tope es el que dimensiona su
// max_connections. Mismo valor que QuotationsApiHarness.
[assembly: CollectionBehavior(MaxParallelThreads = Modules.Customers.IntegrationTests.CustomersApiHarness.MaxParallelThreads)]

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// El arranque compartido de las pruebas de integracion del modulo.
///
/// Vive una sola vez, como en companies: es el mismo arranque en todos los archivos de prueba, y
/// con una copia por archivo basta con que alguien ajuste una para que las demas prueben contra
/// otra configuracion sin que nada avise.
/// </summary>
internal static class CustomersApiHarness
{
    /// <summary>Las pruebas que corren a la vez (<c>CollectionBehavior</c>, arriba) y el cupo del pool.</summary>
    public const int MaxParallelThreads = 16;

    /// <summary>Las conexiones de un host propio en el peor caso: 45 a 47 medidas al arrancar (2026-11-30), con un pool de Npgsql
    /// sin un tope menor (los inicializadores de cada módulo corren a la vez y lo dejan lleno hasta que el host se cierra).</summary>
    public const int OwnHostConnections = 48;

    public const string TenantId = "01900000-0000-7000-8000-000000000001";
    public const string SubjectId = "01900000-0000-7000-8000-000000000002";
    public const string OtherTenantId = "01900000-0000-7000-8000-0000000000ff";
    public const string OtherSubjectId = "01900000-0000-7000-8000-0000000000fe";

    public static string CustomersUrl(string tenantId = TenantId) =>
        $"/api/v1/tenants/{tenantId}/customers";

    public static string ClassificationsUrl(string tenantId = TenantId) =>
        $"{CustomersUrl(tenantId)}/classifications";

    private const string TemplateDatabase = "qep_template_customers";

    // Un solo contenedor por ensamblado, con una plantilla ya migrada: cada prueba clona la plantilla
    // (CREATE DATABASE … TEMPLATE) y su host sólo comprueba que no hay migraciones pendientes. Copia de
    // QuotationsApiHarness: no hay un proyecto de pruebas compartido donde ponerlo.
    // El servidor arrancado, o la falla que no es pasajera, una vez por ensamblado (SharedServerStart, tests/Shared): un
    // transitorio de Docker se reintenta y una plantilla rota hace fallar al instante a todas las pruebas, no de a una.
    private static readonly SharedServerStart<PostgreSqlContainer> SharedServer = new(StartServerAsync);

    // Postgres rechaza dos CREATE DATABASE simultáneos desde la misma plantilla: los clones van de a uno.
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    /// <summary>Una base limpia y migrada para esta prueba, clonada de la plantilla. Se borra en
    /// <c>DisposeAsync</c>.</summary>
    public static async Task<TestDatabase> StartDatabaseAsync()
    {
        var server = await SharedServerAsync();
        var name = $"t_{Guid.CreateVersion7():N}";
        using (TestPhaseTiming.Measure("clone-wait"))
        {
            await CloneGate.WaitAsync(TestContext.Current.CancellationToken);
        }

        try
        {
            using (TestPhaseTiming.Measure("clone"))
            {
                await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\" TEMPLATE \"{TemplateDatabase}\"");
            }
        }
        finally
        {
            CloneGate.Release();
        }

        return new TestDatabase(server, name);
    }

    /// <summary>Un par base + host prestado del pool (<see cref="CustomersTestPool"/>): la forma normal de una prueba que corre con
    /// la configuración por defecto. El host no corre <c>IHostedService</c>; una prueba que espera el efecto de un worker sigue con
    /// <see cref="StartDatabaseAsync"/> y su propio <see cref="QepApiFactory"/>.</summary>
    public static Task<PooledLease> RentAsync() => CustomersTestPool.RentAsync();

    /// <summary>Una base vacía, sin migrar, en el mismo servidor. Para las pruebas de migración, que suben
    /// desde cero hasta una migración puntual (y bajan): un clon de la plantilla ya trae todo.</summary>
    public static async Task<TestDatabase> StartEmptyDatabaseAsync()
    {
        var server = await SharedServerAsync();
        var name = $"e_{Guid.CreateVersion7():N}";
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{name}\"");
        return new TestDatabase(server, name);
    }

    /// <summary>Geography entera, para las pruebas de migración: Customers referencia <c>geography.cities</c> desde
    /// <c>AddCustomerCityAndClassification</c>.</summary>
    public static async Task MigrateGeographyToLatestAsync(string connectionString)
    {
        await using var geography = new GeographyDbContext(
            new DbContextOptionsBuilder<GeographyDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "geography"))
                .Options);
        await geography.Database.MigrateAsync(TestContext.Current.CancellationToken);
    }

    public static CustomersDbContext NewCustomersContext(string connectionString) =>
        new(new DbContextOptionsBuilder<CustomersDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", "customers"))
            .Options);

    /// <summary>La primera columna de cada fila, como texto.</summary>
    public static async Task<List<string>> ColumnAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            values.Add(reader.GetValue(0).ToString()!);
        }

        return values;
    }

    /// <summary>Un contenedor propio, sin migrar (lo migra el host al arrancar). Sólo para la prueba que cambia la
    /// configuración del servidor (<c>ALTER SYSTEM</c>): en el servidor compartido les cambiaría a todas las demás.</summary>
    public static async Task<PostgreSqlContainer> StartOwnServerAsync()
    {
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            .Build();
        await server.StartWithCleanPoolAsync(TestContext.Current.CancellationToken);
        return server;
    }

    private static Task<PostgreSqlContainer> SharedServerAsync() => SharedServer.GetAsync();

    private static async Task<PostgreSqlContainer> StartServerAsync()
    {
        var server = await DockerTransientRetry.RunAsync(StartServerContainerAsync);
        try
        {
            await CreateTemplateAsync(server);
        }
        catch
        {
            // La plantilla falló con el contenedor ya arriba: sin esto quedaría vivo y el siguiente intento levantaría otro.
            await server.DisposeAsync();
            throw;
        }

        return server;
    }

    // Un intento: un contenedor que no llega a estar listo se dispone antes de lanzar, para que el reintento no deje otro vivo.
    private static async Task<PostgreSqlContainer> StartServerContainerAsync()
    {
        // Sin el token de una prueba: el servidor es de todas, y cancelar la primera no puede dejar a las
        // demás sin base.
        var server = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase("qep")
            .WithUsername("qep")
            .WithPassword("qep-integration")
            // Las clases corren en paralelo (MaxParallelThreads, arriba), cada prueba con su host y sus pools
            // de Npgsql por módulo, más los workers: el límite por defecto (100) se agota con 53300. Mismo
            // margen que QuotationsApiHarness. fsync, synchronous_commit y full_page_writes apagados: la base
            // es desechable y lo que se mide es la lógica, no la durabilidad.
            .WithCommand(
                "-c", "max_connections=900",
                "-c", "fsync=off",
                "-c", "synchronous_commit=off",
                "-c", "full_page_writes=off")
            .Build();
        try
        {
            await server.StartWithCleanPoolAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TestContext.Current.SendDiagnosticMessage(
                $"customers-harness: the shared Postgres did not start ({exception.GetType().Name}: {exception.Message})");
            await DisposeQuietlyAsync(server);
            throw;
        }

        return server;
    }

    private static async Task DisposeQuietlyAsync(PostgreSqlContainer server)
    {
        try
        {
            await server.DisposeAsync();
        }
#pragma warning disable CA1031 // El contenedor ya falló: la excepción que importa es la del arranque, no la de su cierre.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            TestContext.Current.SendDiagnosticMessage(
                $"customers-harness: could not dispose a failed Postgres container ({exception.GetType().Name})");
        }
    }

    private static async Task CreateTemplateAsync(PostgreSqlContainer server)
    {
        await ExecuteAdminAsync(server, $"CREATE DATABASE \"{TemplateDatabase}\"");

        // El host migra al arrancar: arrancarlo una vez contra la plantilla la deja con todo.
        using (var factory = new QepApiFactory(ConnectionStringFor(server, TemplateDatabase)))
        using (factory.CreateClient())
        {
        }

        // Una conexión viva a la plantilla haría fallar todos los clones.
        NpgsqlConnection.ClearAllPools();
        await ExecuteAdminAsync(server, $"ALTER DATABASE \"{TemplateDatabase}\" WITH ALLOW_CONNECTIONS false");
    }

    private static string ConnectionStringFor(PostgreSqlContainer server, string database) =>
        new NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = database }.ConnectionString;

    private static async Task ExecuteAdminAsync(PostgreSqlContainer server, string sql)
    {
        await using var connection = new NpgsqlConnection(server.GetConnectionString());
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>La base de una prueba en el servidor compartido.</summary>
    public sealed class TestDatabase(PostgreSqlContainer server, string name) : IAsyncDisposable
    {
        public string GetConnectionString() => ConnectionStringFor(server, name);

        public async ValueTask DisposeAsync()
        {
            using var phase = TestPhaseTiming.Measure("drop");
            NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
            await ExecuteAdminAsync(server, $"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
        }
    }

    // Este harness usa un tenant que no pasa por el registro. ExportCustomersHandler nombra el
    // archivo con la hora del tenant (spec 2026-09-17, punto 8a), y sin su fila en
    // tenancy.tenants TenantClock responde tenancy.tenant.not_found.
    //
    // Spec 2026-10-07: con fila, el stub enmascara, así que el tenant también necesita sus módulos.
    // Los siete y no sólo customers: TenantId (...0001) es el tenant de desarrollo que comparten
    // TODAS las pruebas de Customers, y una vez sembrado el stub lo enmascara para cualquier request
    // contra esta base, pida el permiso que pida. Inserta sólo las claves que faltan (ON CONFLICT DO
    // NOTHING), así que se puede llamar dos veces sobre la misma base, o sobre un tenant ya sembrado
    // sin módulos, sin duplicar ni fallar.
    public static async Task SeedTenantAsync(QepApiFactory factory, string tenantId = TenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = new Modules.Tenancy.Domain.TenantId(Guid.Parse(tenantId));
        var now = DateTimeOffset.UtcNow;
        var existing = await tenancy.Tenants.FindAsync(
            [id], TestContext.Current.CancellationToken);
        if (existing is null)
        {
            tenancy.Tenants.Add(Modules.Tenancy.Domain.Tenant.Create(
                id,
                "customers-export-tests",
                "Customers Export Tests",
                "es-CO",
                "America/Bogota",
                "yyyy-MM-dd",
                Modules.Tenancy.Domain.MembershipId.New(),
                now));
            await tenancy.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        foreach (var key in Modules.Tenancy.Domain.TenantModuleKeys.All)
        {
            await tenancy.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO tenancy.tenant_modules (tenant_id, module_key, enabled_at, source)
                VALUES ({id.Value}, {key.Value}, {now}, {Modules.Tenancy.Domain.TenantModuleSources.Seed})
                ON CONFLICT (tenant_id, module_key) DO NOTHING
                """,
                TestContext.Current.CancellationToken);
        }
    }

    // Cambia el formato de fecha del tenant sembrado (D-R7, spec 2026-10-23). Va después de
    // SeedTenantAsync: antes no hay fila que actualizar.
    public static async Task SetTenantDateFormatAsync(
        QepApiFactory factory, string dateFormat, string tenantId = TenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = Guid.Parse(tenantId);
        await tenancy.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE tenancy.tenants SET date_format = {dateFormat} WHERE id = {id}",
            TestContext.Current.CancellationToken);
    }

    // Spec 2026-10-26: fija el requisito de tipo de persona del tenant sembrado. Va después de SeedTenantAsync.
    public static async Task SetTenantPersonTypeRequirementAsync(
        QepApiFactory factory, string requirement, string tenantId = TenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = Guid.Parse(tenantId);
        await tenancy.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE tenancy.tenants SET person_type_requirement = {requirement} WHERE id = {id}",
            TestContext.Current.CancellationToken);
    }

    // Politica de campos del cliente del tenant sembrado (document/city x al guardar/al facturar). Va despues de SeedTenantAsync.
    public static async Task SetTenantCustomerFieldPolicyAsync(
        QepApiFactory factory,
        bool documentOnSave,
        bool documentOnBilling,
        bool cityOnSave,
        bool cityOnBilling,
        string tenantId = TenantId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
        var id = Guid.Parse(tenantId);
        await tenancy.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE tenancy.tenants SET
                customer_document_required_on_save = {documentOnSave},
                customer_document_required_on_billing = {documentOnBilling},
                customer_city_required_on_save = {cityOnSave},
                customer_city_required_on_billing = {cityOnBilling}
            WHERE id = {id}
            """,
            TestContext.Current.CancellationToken);
    }

    // El stub de desarrollo concede solo los defaults de tenancy cuando X-Permissions no esta
    // (DevelopmentAuthenticationHandler.ResolvePermissions), asi que un permiso de customers hay
    // que pedirlo explicitamente. Pasarlo por prueba mantiene cada 403 atribuible: sin esto, una
    // prueba cross-tenant pasaria simplemente porque el llamador no tenia ningun permiso del
    // modulo, y seguiria pasando aunque se rompiera el aislamiento de tenant.
    // Sin que la fabrica lo guarde (CreateUntrackedClient): un host del pool vive todo el ensamblado y su lista de clientes solo
    // creceria. Mismas opciones que factory.CreateClient(); el cliente lo dispone la prueba.
    public static HttpClient CreateClient(
        QepApiFactory factory,
        string subjectId,
        string tenantId,
        params string[] permissions)
    {
        var client = factory.CreateUntrackedClient();
        client.DefaultRequestHeaders.Add("X-Subject-Id", subjectId);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId);
        if (permissions.Length > 0)
        {
            client.DefaultRequestHeaders.Add("X-Permissions", string.Join(',', permissions));
        }

        return client;
    }

    public static HttpClient CreateManager(QepApiFactory factory) =>
        CreateClient(
            factory,
            SubjectId,
            TenantId,
            CustomersPermissions.CustomerRead,
            CustomersPermissions.CustomerManage,
            CustomersPermissions.ClassificationRead,
            CustomersPermissions.ClassificationManage);

    /// <summary>Crea una etiqueta en el catálogo y devuelve su id.</summary>
    public static async Task<Guid> CreateTagAsync(HttpClient client, string name, string tenantId = TenantId)
    {
        var response = await client.PostAsJsonAsync(
            $"{CustomersUrl(tenantId)}/tags", new { name, color = "blue" }, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var tag = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return tag.GetProperty("id").GetGuid();
    }

    /// <summary>Deja al cliente exactamente con esas etiquetas.</summary>
    public static async Task AssignTagsAsync(HttpClient client, Guid customerId, Guid[] tagIds, string tenantId = TenantId) =>
        (await client.PutAsJsonAsync(
            $"{CustomersUrl(tenantId)}/{customerId}/tags", new { tagIds }, TestContext.Current.CancellationToken))
        .EnsureSuccessStatusCode();

    /// <summary>Un gestor de clientes que además administra etiquetas.</summary>
    public static HttpClient CreateTagger(QepApiFactory factory, string subjectId = SubjectId, string tenantId = TenantId) =>
        CreateClient(
            factory,
            subjectId,
            tenantId,
            CustomersPermissions.CustomerRead,
            CustomersPermissions.CustomerManage,
            CustomersPermissions.TagManage,
            CustomersPermissions.ClassificationRead,
            CustomersPermissions.ClassificationManage);

    /// <summary>Un cliente incompleto, como el que deja el primer mensaje de WhatsApp.</summary>
    public static async Task<Guid> SeedIncompleteAsync(QepApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var directory = scope.ServiceProvider.GetRequiredService<ICustomerWhatsAppDirectory>();
        return (await directory.EnsureAsync(
            Guid.Parse(TenantId),
            new WhatsAppContact("CO.1349120865530274", "+573001234567", "Laura Pérez", null),
            TestContext.Current.CancellationToken)).CustomerId;
    }

    public static HttpClient CreateImporter(QepApiFactory factory) =>
        CreateClient(
            factory,
            SubjectId,
            TenantId,
            CustomersPermissions.CustomerRead,
            CustomersPermissions.CustomerImport);

    /// <summary>
    /// Una ciudad real (Geography no tiene tenant: los datos son los que siembra
    /// <c>GeographySeeder</c> en cada arranque) y el codigo DIVIPOLA de su departamento, que es la
    /// mitad del CUC que el backend va a emitir. No se hardcodea ningun id: los dos endpoints de
    /// Geography ya existen y son la unica fuente confiable de ids reales en esta base de prueba.
    /// </summary>
    // CityName y DepartmentName al final, agregados para la importacion masiva (Fase 5): el Excel
    // resuelve por nombre, no por id, asi que las pruebas de import necesitan el texto exacto que
    // hay que escribir en las celdas de Departamento y Ciudad. DepartmentId se agrego para el
    // filtro multiple de Departamento/Ciudad del listado, que filtra por id, no por nombre.
    public sealed record CityFixture(
        Guid CityId,
        Guid DepartmentId,
        string DepartmentDivipolaCode,
        string CityName,
        string DepartmentName);

    /// <summary>El id de Madrid (codigo 28) en el catalogo de regiones de Espana que siembra Geography: la region que las
    /// pruebas de provincia guardada mandan como <c>regionId</c>.</summary>
    public static async Task<Guid> MadridRegionIdAsync(HttpClient client)
    {
        var regions = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/countries/ES/regions", TestContext.Current.CancellationToken);
        return regions.EnumerateArray()
            .Single(region => region.GetProperty("code").GetString() == "28")
            .GetProperty("id").GetGuid();
    }

    public static async Task<CityFixture> EnsureCityAsync(HttpClient client) =>
        (await EnsureCitiesAsync(client, 1))[0];

    /// <summary>
    /// La version de <see cref="EnsureCityAsync"/> que devuelve varios departamentos **distintos**,
    /// cada uno con al menos una ciudad. La usa la importacion masiva para probar "una ciudad que
    /// no pertenece al departamento indicado": el nombre de la ciudad del segundo fixture existe en
    /// la base, pero no bajo el departamento del primero.
    /// </summary>
    public static async Task<IReadOnlyList<CityFixture>> EnsureCitiesAsync(HttpClient client, int count)
    {
        var departments = await client.GetFromJsonAsync<List<GeographyDepartmentDto>>(
            "/api/v1/departments", TestContext.Current.CancellationToken);
        Assert.NotNull(departments);
        Assert.NotEmpty(departments);

        var fixtures = new List<CityFixture>();

        // No todos los departamentos vienen con la misma certeza de tener municipios en el JSON
        // de prueba (San Andres, por ejemplo, es chico); se recorre hasta encontrar los que
        // necesita el llamador en vez de asumir que los primeros los tienen.
        foreach (var department in departments)
        {
            if (fixtures.Count >= count)
            {
                break;
            }

            var cities = await client.GetFromJsonAsync<List<GeographyCityDto>>(
                $"/api/v1/cities?departmentId={department.Id}",
                TestContext.Current.CancellationToken);
            if (cities is { Count: > 0 })
            {
                fixtures.Add(new CityFixture(
                    cities[0].Id,
                    department.Id,
                    department.DivipolaCode,
                    cities[0].Name,
                    department.Name));
            }
        }

        if (fixtures.Count < count)
        {
            throw new InvalidOperationException(
                $"Only {fixtures.Count} department(s) in the seeded DIVIPOLA data have at least " +
                $"one city; {count} were requested.");
        }

        return fixtures;
    }

    private sealed record GeographyDepartmentDto(Guid Id, string DivipolaCode, string Name);

    private sealed record GeographyCityDto(Guid Id, string DivipolaCode, string Name, Guid DepartmentId);

    /// <summary>
    /// Una fila del Excel de importacion, para armar workbooks de prueba sin repetir las trece
    /// columnas en cada test. Todos los parametros son opcionales — un test que quiere una fila
    /// invalida por una celda vacia la pasa en null. Telefono y correo traen un valor por defecto
    /// porque son obligatorios. <c>Cuc</c> vacio (el default) es una
    /// fila que crea; con un valor, una fila que actualiza el cliente con ese Cuc.
    /// </summary>
    public sealed record ExcelRowInput(
        string? Cuc = null,
        string? Name = "Verde Esencial S.A.S.",
        string? BusinessName = null,
        string? IdentificationType = "NIT",
        string? IdentificationNumber = "900.123.456-1",
        string? Phone = "3001234567",
        string? Email = "compras@verde.co",
        string? Address = "Calle 10 # 45-12",
        string? Department = null,
        string? City = null,
        string? Classification = null,
        string? Retefuente = null,
        string? ReteIca = null,
        string? VatSurplus = null,
        string? LegacyWithRetention = null,
        string? Company = null,
        string? Tags = null);

    /// <summary>
    /// Arma un <c>.xlsx</c> real en memoria con ClosedXML — las pruebas de import ya no suben
    /// basura ASCII con extension <c>.xlsx</c>, porque el parseo ahora es real y basura no es un
    /// Excel valido.
    /// </summary>
    public static MultipartFormDataContent BuildExcelUpload(
        string fileName,
        IReadOnlyList<ExcelRowInput> rows,
        IReadOnlyList<string>? headers = null)
    {
        var columns = headers ?? CustomerImportColumns.Ordered;

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add("Clientes");
        for (var column = 0; column < columns.Count; column++)
        {
            sheet.Cell(1, column + 1).Value = columns[column];
        }

        // Cada celda se escribe bajo la cabecera de su nombre, no por posicion: es como la lee
        // el parser, y asi una columna que se agrega al contrato no corre las demas en silencio
        // (a054cfd agrego "Razon Social" en la tercera posicion y desplazo todo el resto).
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var valueByColumn = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [CustomerImportColumns.Cuc] = row.Cuc,
                [CustomerImportColumns.Name] = row.Name,
                [CustomerImportColumns.BusinessName] = row.BusinessName,
                [CustomerImportColumns.IdentificationType] = row.IdentificationType,
                [CustomerImportColumns.IdentificationNumber] = row.IdentificationNumber,
                [CustomerImportColumns.Phone] = row.Phone,
                [CustomerImportColumns.Email] = row.Email,
                [CustomerImportColumns.Address] = row.Address,
                [CustomerImportColumns.Department] = row.Department,
                [CustomerImportColumns.City] = row.City,
                [CustomerImportColumns.Classification] = row.Classification,
                [CustomerImportColumns.Retefuente] = row.Retefuente,
                // Spec ReteICA por empresa (A3): la columna salió de la plantilla, pero un archivo de un develop local
                // todavía puede traerla y se lee ignorándola.
                ["ReteICA"] = row.ReteIca,
                [CustomerImportColumns.VatSurplus] = row.VatSurplus,
                // La columna que ya no existe: un archivo viejo todavia la trae y se lee ignorandola.
                ["Con Retencion"] = row.LegacyWithRetention,
                [CustomerImportColumns.Company] = row.Company,
                [CustomerImportColumns.Tags] = row.Tags
            };
            for (var column = 0; column < columns.Count; column++)
            {
                if (valueByColumn.TryGetValue(columns[column], out var value) && value is not null)
                {
                    sheet.Cell(index + 2, column + 1).Value = value;
                }
            }
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(stream.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue(
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        content.Add(file, "file", fileName);
        return content;
    }

    /// <summary>
    /// Inserta una tasa en <c>catalog.tax_rates</c> por SQL (Customers nunca referencia Catalog) y devuelve su id.
    /// </summary>
    public static async Task<Guid> InsertTaxRateAsync(
        string connectionString,
        string name,
        string type,
        decimal percentage,
        bool isActive = true,
        string country = "CO",
        string tenantId = TenantId)
    {
        var id = Guid.CreateVersion7();
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            """
            INSERT INTO catalog.tax_rates
                (id, tenant_id, name, percentage, type, country, minimum_base, is_active, version, created_at, updated_at)
            VALUES (@id, @tenantId, @name, @percentage, @type, @country, NULL, @isActive, 1, now(), now())
            """,
            connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenantId", Guid.Parse(tenantId));
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("percentage", percentage);
        command.Parameters.AddWithValue("type", type);
        command.Parameters.AddWithValue("country", country);
        command.Parameters.AddWithValue("isActive", isActive);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        return id;
    }

    /// <summary>Da de alta una clasificacion de cliente y devuelve su id y su prefijo.</summary>
    public static async Task<ClientClassificationResponse> CreateClassificationAsync(
        HttpClient client,
        string name = "Mediano",
        string prefix = "CLI",
        string tenantId = TenantId)
    {
        var response = await client.PostAsJsonAsync(
            ClassificationsUrl(tenantId),
            new { name, prefix },
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var classification = await response.Content.ReadFromJsonAsync<ClientClassificationResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(classification);
        return classification;
    }

    /// <summary>
    /// El cuerpo minimo de un alta, con lo obligatorio y nada mas.
    ///
    /// Colombiano por defecto, que es el caso normal del padron: manda <c>cityId</c> (DIVIPOLA) y
    /// deja <c>cityName</c> en nulo. Para un cliente de afuera esta
    /// <see cref="NewForeignCustomerBody"/>, que hace exactamente lo contrario.
    /// </summary>
    public static object NewCustomerBody(
        Guid cityId,
        Guid? classificationId,
        string name = "Verde Esencial S.A.S.",
        string identificationType = "NIT",
        string identificationNumber = "900.123.456-1",
        string address = "Calle 10 # 45-12",
        bool withRetention = false,
        bool vatSurplus = false,
        string phone = "310 935 2187",
        string email = "compras@verde.co") =>
        new
        {
            name,
            identificationType,
            identificationNumber,
            phone,
            email,
            address,
            country = "CO",
            cityId,
            classificationId,
            withRetention,
            vatSurplus
        };

    /// <summary>
    /// El cuerpo de un alta de un cliente que **no** es de Colombia: sin <c>cityId</c> —DIVIPOLA
    /// no describe ninguna ciudad de afuera— y con la ciudad escrita a mano.
    /// </summary>
    public static object NewForeignCustomerBody(
        Guid classificationId,
        string country = "ES",
        string? cityName = "Madrid",
        string name = "Verde Esencial S.L.",
        string identificationType = "NIF",
        string identificationNumber = "B-12345678",
        string address = "Calle Gran Via 28",
        string phone = "+34 910 000 000",
        string email = "compras@verde.es") =>
        new
        {
            name,
            identificationType,
            identificationNumber,
            phone,
            email,
            address,
            country,
            cityName,
            classificationId,
            withRetention = false,
            vatSurplus = false
        };

    /// <summary>Da de alta un cliente y devuelve la respuesta ya deserializada.</summary>
    public static async Task<CustomerResponse> CreateCustomerAsync(
        HttpClient client,
        Guid cityId,
        Guid? classificationId,
        string name = "Verde Esencial S.A.S.",
        string identificationNumber = "900.123.456-1",
        string tenantId = TenantId)
    {
        var response = await client.PostAsJsonAsync(
            CustomersUrl(tenantId),
            NewCustomerBody(
                cityId,
                classificationId,
                name: name,
                identificationNumber: identificationNumber),
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer;
    }

    /// <summary>Deja un cliente guardado con un país y un tipo de documento que la regla de hoy no admitiría (filas anteriores a
    /// la regla), saltándose la API que ya no las deja crear.</summary>
    public static async Task ForceIdentificationAsync(
        string connectionString, Guid customerId, string country, string? cityName, string identificationType)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE customers.customers
            SET country = @country, city_id = NULL, city_name = @cityName, identification_type = @type
            WHERE id = @id
            """;
        command.Parameters.AddWithValue("country", country);
        command.Parameters.AddWithValue("cityName", (object?)cityName ?? DBNull.Value);
        command.Parameters.AddWithValue("type", identificationType);
        command.Parameters.AddWithValue("id", customerId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>Deja una fila como la deja la fusion: apunta al que queda, con la fecha, inactiva y con la version subida.
    /// Las pruebas de escrituras y de lecturas sobre un fusionado la usan sin pasar por la ruta de fusion.</summary>
    public static async Task MarkMergedAsync(string connectionString, Guid mergedId, Guid survivorId)
    {
        await using var connection = new Npgsql.NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE customers.customers
            SET merged_into_id = @survivor, merged_at = now(), is_active = false, version = version + 1
            WHERE id = @merged
            """;
        command.Parameters.AddWithValue("survivor", survivorId);
        command.Parameters.AddWithValue("merged", mergedId);
        Assert.Equal(1, await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));
    }

    public static async Task<CustomersResponse> ListAsync(HttpClient client, string query)
    {
        var response = await client.GetFromJsonAsync<CustomersResponse>(
            $"{CustomersUrl()}{query}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(response);
        return response;
    }

    /// <summary>La ficha completa de un cliente, como la devuelve <c>GET /customers/{id}</c>.</summary>
    public static async Task<CustomerResponse> GetAsync(
        HttpClient client, Guid customerId, string tenantId = TenantId)
    {
        var customer = await client.GetFromJsonAsync<CustomerResponse>(
            $"{CustomersUrl(tenantId)}/{customerId}",
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer;
    }

    /// <summary>
    /// <c>PUT /customers/{id}</c> con el <c>If-Match</c> de la versión vigente (tarjeta gXTzsqKn: el PUT lo exige). Lee la ficha justo
    /// antes, como hace la pantalla; si no se puede leer (otra empresa, o un cliente que no existe), manda <c>"1"</c> y deja que el PUT
    /// responda su propio error (403, 404): la autorización y la existencia se resuelven antes de comparar la versión.
    /// </summary>
    public static async Task<HttpResponseMessage> PutCustomerAsync(HttpClient client, Guid customerId, object body)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var current = await client.GetAsync($"{CustomersUrl()}/{customerId}", cancellationToken);
        var version = current.IsSuccessStatusCode
            ? (await current.Content.ReadFromJsonAsync<CustomerResponse>(cancellationToken))!.Version
            : 1;
        using var request = new HttpRequestMessage(HttpMethod.Put, $"{CustomersUrl()}/{customerId}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>Agrega una direccion de envio a la libreta (<c>POST /customers/{id}/addresses</c>)
    /// y devuelve la ficha completa, como hace el endpoint. Otra calle y otra ciudad por defecto:
    /// las pruebas del spec 2026-09-18 necesitan que la libreta y el domicilio sean distinguibles.
    /// El telefono no viaja y llega null, que es lo que admite CustomerAddressRequest.</summary>
    public static async Task<CustomerResponse> AddAddressAsync(
        HttpClient client,
        Guid customerId,
        Guid cityId,
        bool isPrincipal = false,
        string name = "Bodega Norte",
        string address = "Carrera 7 # 71-21",
        string tenantId = TenantId)
    {
        var response = await client.PostAsJsonAsync(
            $"{CustomersUrl(tenantId)}/{customerId}/addresses",
            new { name, address, cityId, isPrincipal },
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer;
    }

    /// <summary><c>POST /customers/{id}/addresses/{addressId}/principal</c>: la operacion que
    /// antes del spec 2026-09-18 movia el domicilio del cliente.</summary>
    public static async Task<CustomerResponse> MakeAddressPrincipalAsync(
        HttpClient client, Guid customerId, Guid addressId, string tenantId = TenantId)
    {
        var response = await client.PostAsync(
            $"{CustomersUrl(tenantId)}/{customerId}/addresses/{addressId}/principal",
            content: null,
            TestContext.Current.CancellationToken);

        response.EnsureSuccessStatusCode();
        var customer = await response.Content.ReadFromJsonAsync<CustomerResponse>(
            TestContext.Current.CancellationToken);
        Assert.NotNull(customer);
        return customer;
    }

    /// <summary>El <c>code</c> del problem+json de una respuesta de error.</summary>
    public static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <summary>
    /// Los nombres de campo del mapa <c>errors</c> de un 422 de validacion. Es el contrato que el
    /// formulario consume: <c>customerFieldErrors</c> descarta cualquier 422 sin este mapa, y mapea
    /// por nombre en PascalCase.
    /// </summary>
    public static async Task<string[]> ValidationFieldsAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(
            TestContext.Current.CancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty("errors", out var errors)
            ? errors.EnumerateObject().Select(property => property.Name).ToArray()
            : [];
    }

    /// <param name="configureServices">
    /// Sustituciones de servicios para la prueba. Corre despues del registro de la aplicacion, asi
    /// que lo que registre acá gana. Lo usa la exportacion para reemplazar el puerto que sube a R2:
    /// no hay bucket en las pruebas, y el doble ademas deja capturar los bytes del Excel generado.
    /// </param>
    /// <param name="hostedServices">
    /// Con <c>false</c> el host no registra ningun <c>IHostedService</c> (los workers de fondo). Es como arrancan los hosts del
    /// pool (<see cref="CustomersTestPool"/>): con 16 hosts vivos, los workers de todos consultaban el mismo Postgres sin que
    /// ninguna prueba los pidiera.
    /// </param>
    public sealed class QepApiFactory(
        string connectionString, Action<IServiceCollection>? configureServices = null, bool hostedServices = true)
        : WebApplicationFactory<Program>
    {
        // host-start: WebApplicationFactory construye el host una sola vez, en la primera resolucion de
        // Services o CreateClient, y lo hace por CreateHost: ahi se mide, sin tocar las pruebas.
        protected override IHost CreateHost(IHostBuilder builder)
        {
            using var phase = TestPhaseTiming.Measure("host-start");
            return base.CreateHost(builder);
        }

        // host-dispose: Dispose (sincrono) o DisposeAsync, segun como cierre la prueba el factory.
        // Una sola medicion aunque DisposeAsync llame a Dispose por dentro.
        private bool _disposeMeasured;

        protected override void Dispose(bool disposing)
        {
            if (_disposeMeasured)
            {
                base.Dispose(disposing);
                return;
            }

            _disposeMeasured = true;
            using var phase = TestPhaseTiming.Measure("host-dispose");
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (_disposeMeasured)
            {
                await base.DisposeAsync();
                return;
            }

            _disposeMeasured = true;
            using (TestPhaseTiming.Measure("host-dispose"))
            {
                await base.DisposeAsync();
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:QepDatabase", connectionString);
            // Pinned, never inherited: the developer's user-secrets may turn the seed on.
            builder.UseSetting("Seed:Enabled", "false");
            builder.UseSetting("OpenTelemetry:Endpoint", string.Empty);
            builder.UseSetting("Storage:R2:AccountId", "test-account");
            builder.UseSetting("Storage:R2:AccessKeyId", "test-access-key");
            builder.UseSetting("Storage:R2:SecretAccessKey", "test-secret");
            builder.UseSetting("Storage:R2:Bucket", "test-bucket");
            // Fijado, nunca heredado de appsettings.json: con "infobip" y las claves de Infobip
            // ausentes, NotificationsOptionsValidator falla al arrancar y todas las pruebas de
            // este proyecto mueren antes de llegar a su asercion. SDD-CT-17.
            builder.UseSetting("Notifications:EmailProvider", "log");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:DryRun", "true");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:MinimumAgeHours", "24");
            builder.UseSetting("Storage:PaymentProofOrphanCleanup:IntervalHours", "24");
            builder.UseSetting("Quotations:PaymentProofs:PublicLinks", "false");

            if (configureServices is not null)
            {
                builder.ConfigureServices(configureServices);
            }

            if (!hostedServices)
            {
                builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
            }
        }
    }
}
