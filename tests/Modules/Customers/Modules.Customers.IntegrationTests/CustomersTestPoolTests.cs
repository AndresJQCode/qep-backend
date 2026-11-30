using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Modules.Tenancy.Infrastructure.Persistence;
using Npgsql;
using static Modules.Customers.IntegrationTests.CustomersApiHarness;
using Membership = Modules.Tenancy.Domain.Membership;
using MembershipId = Modules.Tenancy.Domain.MembershipId;

namespace Modules.Customers.IntegrationTests;

/// <summary>
/// Las pruebas del propio pool corren solas (<see cref="CustomersTestPoolRunsAlone"/>): cuentan pares y esperan prestamos, y con
/// otras clases pidiendo pares a la vez esas cuentas dependerian de lo que este corriendo al lado.
/// </summary>
[CollectionDefinition(nameof(CustomersTestPoolRunsAlone), DisableParallelization = true)]
public sealed class CustomersTestPoolRunsAlone;

[Collection(nameof(CustomersTestPoolRunsAlone))]
public sealed class CustomersTestPoolTests
{
    // 53300 en Shopify (2026-11-30): un host propio llena su pool de Npgsql al arrancar y lo tiene hasta que se cierra. El peor caso
    // es un host propio por hilo más los pares del pool (hasta 4 cada uno: el host sin workers y la conexión de la prueba), y
    // tiene que caber en el servidor compartido del ensamblado.
    [Fact]
    public async Task TheSharedServerFitsTheWorstCaseOfTheAssembly()
    {
        await using var lease = await CustomersTestPool.RentAsync();
        const int PairConnections = 4;
        var worstCase = (CustomersApiHarness.MaxParallelThreads * CustomersApiHarness.OwnHostConnections) + (CustomersTestPool.Capacity * PairConnections);

        await using var connection = new Npgsql.NpgsqlConnection(lease.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new Npgsql.NpgsqlCommand(
            "SELECT setting::bigint FROM pg_settings WHERE name = 'max_connections'", connection);
        var maxConnections = (long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;

        Assert.True(maxConnections >= worstCase, $"max_connections={maxConnections}, worst case={worstCase}");
        Assert.Equal(CustomersApiHarness.MaxParallelThreads, CustomersTestPool.Capacity);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALeaseDoesNotSeeTheCustomersOfThePrevious()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var client = CreateManager(lease.Factory);
            var city = await EnsureCityAsync(client);
            var classification = await CreateClassificationAsync(client);
            await CreateCustomerAsync(client, city.CityId, classification.Id);
        }

        await using var next = await RentTheSamePairAsync(used);
        using var nextClient = CreateManager(next.Factory);
        var customers = await ListAsync(nextClient, string.Empty);

        Assert.Equal(0, customers.Total);
    }

    // El CUC no sale de una secuencia: lo numera la tabla customers.cuc_counters (CucGenerator), que la limpieza vacia.
    [Fact]
    public async Task ASecondLeaseStartsTheCucCounterAgain()
    {
        string? firstCuc;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var client = CreateManager(lease.Factory);
            var city = await EnsureCityAsync(client);
            var classification = await CreateClassificationAsync(client);
            firstCuc = (await CreateCustomerAsync(client, city.CityId, classification.Id, identificationNumber: "900.123.456-1")).Cuc;
            await CreateCustomerAsync(client, city.CityId, classification.Id, name: "Otro", identificationNumber: "900.654.321-1");
        }

        await using var next = await RentTheSamePairAsync(used);
        using var nextClient = CreateManager(next.Factory);
        var nextCity = await EnsureCityAsync(nextClient);
        var nextClassification = await CreateClassificationAsync(nextClient);
        var again = await CreateCustomerAsync(nextClient, nextCity.CityId, nextClassification.Id, identificationNumber: "900.123.456-1");

        Assert.NotNull(firstCuc);
        Assert.Equal(firstCuc, again.Cuc);
    }

    // Una secuencia de verdad: la identity de customers.data_consents.sequence. Sin restaurarla, el segundo prestamo seguiria
    // contando desde donde la dejo el primero.
    [Fact]
    public async Task ASecondLeaseStartsTheSequencesAgain()
    {
        const string Next = "SELECT nextval(pg_get_serial_sequence('customers.data_consents', 'sequence'))";
        long first;
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            first = await ScalarAsync(lease.ConnectionString, Next);
            await ScalarAsync(lease.ConnectionString, Next);
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(first, await ScalarAsync(next.ConnectionString, Next));
    }

    // La cache de permisos del pod (MemoryPermissionCache) guarda lo resuelto por (usuario, tenant), y todas las pruebas usan el
    // mismo usuario y tenant. Con el stub por headers ningun request pasa por ella (ExternalClaimsTransformation deja intacto el
    // principal del stub), asi que se prueba el servicio que la usa: el primer prestamo resuelve con una membresia admin; el
    // segundo, sin membresia, tiene que resolver null y no lo que quedo en la cache.
    [Fact]
    public async Task APermissionResolvedInOneLeaseIsNotServedToTheNext()
    {
        var subject = Guid.Parse(SubjectId);
        var tenant = Guid.Parse(TenantId);
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            await SeedTenantAsync(lease.Factory);
            await using (var scope = lease.Factory.Services.CreateAsyncScope())
            {
                var tenancy = scope.ServiceProvider.GetRequiredService<TenancyDbContext>();
                tenancy.Memberships.Add(Membership.CreateActive(
                    MembershipId.New(), subject, new Modules.Tenancy.Domain.TenantId(tenant), ["admin"], "signup",
                    DateTimeOffset.UtcNow));
                await tenancy.SaveChangesAsync(Ct);
            }

            Assert.NotEmpty(await ResolvePermissionsAsync(lease.Factory, subject, tenant) ?? []);
        }

        await using var next = await RentTheSamePairAsync(used);
        await SeedTenantAsync(next.Factory);

        Assert.Null(await ResolvePermissionsAsync(next.Factory, subject, tenant));
    }

    [Fact]
    public async Task ARentThatFindsThePoolExhaustedFailsAfterTheWaitLimit()
    {
        var held = (await Task.WhenAll(Enumerable.Range(0, CustomersTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        var limit = CustomersTestPool.WaitLimit;
        try
        {
            CustomersTestPool.WaitLimit = TimeSpan.FromSeconds(1);

            var exhausted = await Assert.ThrowsAsync<TimeoutException>(RentAsync);

            Assert.Contains($"live={CustomersTestPool.Capacity}", exhausted.Message, StringComparison.Ordinal);
            Assert.Contains("free=0", exhausted.Message, StringComparison.Ordinal);
            Assert.Contains("waiters=1", exhausted.Message, StringComparison.Ordinal);
        }
        finally
        {
            CustomersTestPool.WaitLimit = limit;
            foreach (var lease in held)
            {
                await lease.DisposeAsync();
            }
        }
    }

    // Un fixture de clase tiene su par toda la clase: con el cupo lleno de prestamos de pruebas, igual recibe uno.
    [Fact]
    public async Task AClassFixtureRentsOutsideTheCapacity()
    {
        var held = (await Task.WhenAll(Enumerable.Range(0, CustomersTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        try
        {
            var forClass = CustomersTestPool.RentForClassAsync();
            Assert.Same(forClass, await Task.WhenAny(forClass, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
            var classLease = await forClass;
            Assert.DoesNotContain(held, lease => lease.ConnectionString == classLease.ConnectionString);
            held.Add(classLease);
        }
        finally
        {
            foreach (var lease in held)
            {
                await lease.DisposeAsync();
            }
        }

        // Devuelto todo, el par de mas que creo la clase no se queda: el pool vuelve a su tope y un prestamo 17 espera otra vez.
        var again = (await Task.WhenAll(Enumerable.Range(0, CustomersTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        try
        {
            var seventeenth = RentAsync();
            var servedAtOnce = ReferenceEquals(
                seventeenth, await Task.WhenAny(seventeenth, Task.Delay(TimeSpan.FromSeconds(2), Ct)));
            if (!servedAtOnce)
            {
                // Que no quede esperando al terminar la prueba: se le devuelve uno.
                await again[0].DisposeAsync();
                again.RemoveAt(0);
            }

            again.Add(await seventeenth);
            Assert.False(servedAtOnce, "A 17th rent was served at once: the pool kept more than Capacity free pairs.");
        }
        finally
        {
            foreach (var lease in again)
            {
                await lease.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task TheSeededRowsSurviveTheCleanup()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            using var client = CreateManager(lease.Factory);
            await EnsureCityAsync(client);
        }

        await using var next = await RentTheSamePairAsync(used);
        using var nextClient = CreateManager(next.Factory);
        var city = await EnsureCityAsync(nextClient);

        Assert.NotEqual(Guid.Empty, city.CityId);
    }

    // La politica por defecto exige el documento al guardar (TheDefaultPolicyStillRequiresTheDocument). Un prestamo la relaja;
    // si la fila del tenant sobreviviera a la limpieza, el siguiente guardaria sin documento.
    [Fact]
    public async Task ATenantSettingFromOneLeaseIsNotSeenByTheNext()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            await SeedTenantAsync(lease.Factory);
            await SetTenantCustomerFieldPolicyAsync(
                lease.Factory, documentOnSave: false, documentOnBilling: true, cityOnSave: false, cityOnBilling: true);
            using var client = CreateManager(lease.Factory);
            var city = await EnsureCityAsync(client);
            var classification = await CreateClassificationAsync(client);

            var relaxed = await client.PostAsJsonAsync(CustomersUrl(), BodyWithoutDocument(city.CityId, classification.Id), Ct);
            Assert.Equal(HttpStatusCode.Created, relaxed.StatusCode);
        }

        await using var next = await RentTheSamePairAsync(used);
        await SeedTenantAsync(next.Factory);
        using var nextClient = CreateManager(next.Factory);
        var nextCity = await EnsureCityAsync(nextClient);
        var nextClassification = await CreateClassificationAsync(nextClient);

        var response = await nextClient.PostAsJsonAsync(
            CustomersUrl(), BodyWithoutDocument(nextCity.CityId, nextClassification.Id), Ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("customers.customer.identification_required", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task ALeaseReturnedAfterAThrowingTestIsCleanForTheNext()
    {
        string? used = null;
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var lease = await RentAsync();
            used = lease.ConnectionString;
            using var client = CreateManager(lease.Factory);
            var city = await EnsureCityAsync(client);
            var classification = await CreateClassificationAsync(client);
            await CreateCustomerAsync(client, city.CityId, classification.Id);
            throw new InvalidOperationException("The test failed after writing.");
        });

        Assert.NotNull(used);
        await using var next = await RentTheSamePairAsync(used);
        using var nextClient = CreateManager(next.Factory);
        var customers = await ListAsync(nextClient, string.Empty);

        Assert.Equal(0, customers.Total);
    }

    [Fact]
    public async Task TheSeventeenthRentWaitsForAReturn()
    {
        var held = (await Task.WhenAll(Enumerable.Range(0, CustomersTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        try
        {
            var created = CustomersTestPool.CreatedPairs;

            var seventeenth = RentAsync();
            Assert.NotSame(seventeenth, await Task.WhenAny(seventeenth, Task.Delay(TimeSpan.FromSeconds(2), Ct)));

            await held[0].DisposeAsync();
            held.RemoveAt(0);
            Assert.Same(seventeenth, await Task.WhenAny(seventeenth, Task.Delay(TimeSpan.FromSeconds(60), Ct)));
            held.Add(await seventeenth);

            Assert.Equal(created, CustomersTestPool.CreatedPairs);
        }
        finally
        {
            foreach (var lease in held)
            {
                await lease.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task APooledHostRunsNoHostedService()
    {
        await using var lease = await RentAsync();

        // Queda uno solo, el servidor web mismo: WebApplicationBuilder agrega GenericWebHostService al construir el host, despues de
        // ConfigureTestServices, y sin el TestServer no arranca. Ningun worker de la aplicacion.
        Assert.Equal(
            ["Microsoft.AspNetCore.Hosting.GenericWebHostService"],
            lease.Factory.Services.GetServices<IHostedService>().Select(service => service.GetType().FullName));
    }

    [Fact]
    public async Task ALeaseWhoseCleanupFailsIsNotReturned()
    {
        string discarded;
        int created;
        var discards = CustomersTestPool.DiscardedPairs;
        await using (var lease = await RentAsync())
        {
            discarded = lease.ConnectionString;
            created = CustomersTestPool.CreatedPairs;
            CustomersTestPool.FailNextCleanupForTests();
        }

        Assert.Equal(discards + 1, CustomersTestPool.DiscardedPairs);

        // Con el par descartado quedan a lo sumo Capacity - 1 pares: pedir Capacity obliga a crear uno, y ninguno es el roto.
        var held = (await Task.WhenAll(Enumerable.Range(0, CustomersTestPool.Capacity).Select(_ => RentAsync()))).ToList();
        try
        {
            Assert.DoesNotContain(held, lease => lease.ConnectionString == discarded);
            Assert.True(CustomersTestPool.CreatedPairs > created);
        }
        finally
        {
            foreach (var lease in held)
            {
                await lease.DisposeAsync();
            }
        }
    }

    // Respawn borra filas, no deshace DDL: una funcion o un trigger que una prueba deja puesto lo detecta la huella del esquema al
    // prestar, y falla la prueba que pide el par, nombrando a la que lo dejo.
    [Fact]
    public async Task ASchemaChangeLeftByATestFailsTheNextRent()
    {
        await using (var lease = await RentAsync())
        {
            await using var connection = new NpgsqlConnection(lease.ConnectionString);
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand(
                "CREATE FUNCTION public.left_by_a_test() RETURNS integer LANGUAGE sql AS 'SELECT 1'", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        CustomersTestPool.ExpectDiscardForTests();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RentAsync);
        Assert.Contains("schema:functions", failure.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ASchemaChangeLeftByATestFailsTheNextRent), failure.Message, StringComparison.Ordinal);

        // El par se descarto: el siguiente prestamo es otro, en su linea base.
        await using var next = await RentAsync();
    }

    // Un renombre no cambia cuántas columnas hay: la huella compara nombre, tipo, nulabilidad y default de cada una. Pasó en Siigo
    // (2026-11-30): dos pruebas renombraban quotations.orders.invoice_number y el par volvía así; las siguientes daban 500 (42703).
    [Fact]
    public async Task ARenamedColumnLeftByATestFailsTheNextRent()
    {
        await using (var lease = await RentAsync())
        {
            await ExecuteAsync(
                lease.ConnectionString, "ALTER TABLE quotations.orders RENAME COLUMN invoice_number TO invoice_number_gone");
        }

        CustomersTestPool.ExpectDiscardForTests();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RentAsync);
        Assert.Contains("schema:columns", failure.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ARenamedColumnLeftByATestFailsTheNextRent), failure.Message, StringComparison.Ordinal);

        await using var next = await RentAsync();
    }

    // Un trigger deshabilitado sigue existiendo: la huella compara también su estado (y su definición).
    [Fact]
    public async Task ADisabledTriggerLeftByATestFailsTheNextRent()
    {
        await using (var lease = await RentAsync())
        {
            await ExecuteAsync(
                lease.ConnectionString, "ALTER TABLE wms.stock_movements DISABLE TRIGGER trg_stock_movements_immutable");
        }

        CustomersTestPool.ExpectDiscardForTests();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RentAsync);
        Assert.Contains("schema:triggers", failure.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ADisabledTriggerLeftByATestFailsTheNextRent), failure.Message, StringComparison.Ordinal);

        await using var next = await RentAsync();
    }

    // wms.stock_movements rechaza UPDATE y DELETE con un trigger (trg_stock_movements_immutable): sin apagarlo, el DELETE de la
    // limpieza fallaba y cada par que tocara el ledger se descartaba. La fila entra sin sus padres (dueno, ubicaciones): con
    // session_replication_role = replica no se revisan las FK, y al trigger le basta una fila cualquiera.
    [Fact]
    public async Task ACleanupThroughAnImmutableTableKeepsThePair()
    {
        string used;
        await using (var lease = await RentAsync())
        {
            used = lease.ConnectionString;
            await InsertStockMovementAsync(lease.ConnectionString);
        }

        await using var next = await RentTheSamePairAsync(used);

        Assert.Equal(0L, await ScalarAsync(next.ConnectionString, "SELECT count(*) FROM wms.stock_movements"));
    }

    // Contar filas no basta para una tabla sembrada: una prueba que edita un pais (o un parametro, o un rol) deja la misma cuenta,
    // y la limpieza no la toca. La linea base compara el contenido de cada tabla sembrada.
    [Fact]
    public async Task AnUpdatedSeededRowFailsTheNextRent()
    {
        await using (var lease = await RentAsync())
        {
            Assert.Equal(
                1,
                await ExecuteAsync(
                    lease.ConnectionString,
                    "UPDATE geography.countries SET name = name || ' (editado)' WHERE code = 'ES'"));
        }

        CustomersTestPool.ExpectDiscardForTests();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(RentAsync);
        Assert.Contains("geography.countries", failure.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(AnUpdatedSeededRowFailsTheNextRent), failure.Message, StringComparison.Ordinal);

        // El par se descarto: el siguiente prestamo es otro, con el pais como lo trae la plantilla.
        await using var next = await RentAsync();
    }

    // Un host del pool vive todo el ensamblado: un cliente que WebApplicationFactory guarda en su lista (_clients) no se suelta
    // hasta que el host se cierra, y con cientos de pruebas por par la lista solo crece.
    [Fact]
    public async Task ALeaseClientIsNotTrackedByTheFactory()
    {
        await using var lease = await RentAsync();
        var tracked = TrackedClients(lease.Factory);
        var before = tracked.Count;

        using (var client = lease.CreateClient())
        {
            // Sin cabeceras del stub: la respuesta no importa, solo que el cliente llega al host y la fabrica no lo guarda.
            (await client.GetAsync(CustomersUrl(), Ct)).Dispose();
        }

        // Los ayudantes del harness (CreateManager y los demas) tampoco: casi todas las pruebas crean asi sus clientes.
        using (var client = CreateManager(lease.Factory))
        {
            await ListAsync(client, string.Empty);
        }

        Assert.Equal(before, tracked.Count);
    }

    // Los libres se prestan en LIFO y estas pruebas corren solas: el siguiente prestamo es el mismo par, ya limpio. Si fuera otro,
    // la limpieza fallo y el par se descarto, y la prueba no estaria mirando lo que dejo el anterior.
    private static async Task<PooledLease> RentTheSamePairAsync(string used)
    {
        var lease = await RentAsync();
        if (used != lease.ConnectionString)
        {
            await lease.DisposeAsync();
            Assert.Fail("The next lease got another pair: the cleanup of the previous one failed and the pair was discarded.");
        }

        return lease;
    }

    private static async Task<long> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }

    private static async Task<int> ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task InsertStockMovementAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SET LOCAL session_replication_role = replica;
            INSERT INTO wms.stock_movements
                (id, tenant_id, owner_id, variant_id, from_location_id, from_status, to_location_id, to_status, quantity, reason,
                 batch_id, idempotency_key, actor_id, actor_type, occurred_at, recorded_at)
            VALUES
                (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), 'Available',
                 gen_random_uuid(), 'Available', 1, 'Receipt', gen_random_uuid(), 'pool-test', gen_random_uuid(), 'User', now(), now());
            """,
            connection,
            transaction);
        await command.ExecuteNonQueryAsync(Ct);
        await transaction.CommitAsync(Ct);
    }

    // La lista privada de WebApplicationFactory con los clientes que crea CreateClient: los dispone al cerrar el host.
    private static System.Collections.IList TrackedClients(CustomersApiHarness.QepApiFactory factory)
    {
        var field = typeof(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>).GetField(
            "_clients", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsAssignableFrom<System.Collections.IList>(field.GetValue(factory));
    }

    private static async Task<IReadOnlyCollection<string>?> ResolvePermissionsAsync(
        CustomersApiHarness.QepApiFactory factory, Guid subject, Guid tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var authorization = scope.ServiceProvider.GetRequiredService<Modules.Authorization.Application.IAuthorizationService>();
        return await authorization.ResolvePermissionsAsync(subject, tenant, Ct);
    }

    private static object BodyWithoutDocument(Guid cityId, Guid classificationId) =>
        new
        {
            name = "Sin Documento S.A.S.",
            identificationType = (string?)null,
            identificationNumber = (string?)null,
            phone = "310 935 2187",
            email = "compras@verde.co",
            address = "Calle 10 # 45-12",
            country = "CO",
            cityId,
            classificationId,
            withRetention = false,
            vatSurplus = false
        };
}
