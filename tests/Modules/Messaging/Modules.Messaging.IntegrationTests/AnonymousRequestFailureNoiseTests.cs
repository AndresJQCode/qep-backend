using System.Net;
using System.Net.Http.Json;
using static Modules.Messaging.IntegrationTests.MessagingApiHarness;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Spec 2026-12-11 (ruido anónimo en <c>platform.request_failures</c>): un request sin autenticar que termina en 401/403/404/405
/// no deja fila, y la falla de un llamador autenticado sí. Cada afirmación de «cero filas» lleva su control positivo: la fila
/// del llamador autenticado, que se espera, así que «no aparece» no es «todavía no se escribió».
/// </summary>
public sealed class AnonymousRequestFailureNoiseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] OtherScope = ["messaging.other.scope"];

    [Fact]
    public async Task AnonymousAccessAndRoutingNoiseWritesNoRow()
    {
        await using var lease = await RentAsync();
        var connectionString = lease.Database.GetConnectionString();
        using var factory = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(factory);
        using var anonymous = factory.CreateClient();
        var missingUrl = $"/api/v1/tenants/{tenant.TenantId}/no-existe";

        var invented = await anonymous.PostAsJsonAsync(missingUrl, new { }, Ct);
        var protectedRoute = await anonymous.PostAsJsonAsync(
            $"/api/v1/tenants/{tenant.TenantId}/messaging/business-hours", new { }, Ct);
        var wrongMethod = await anonymous.DeleteAsync("/health/live", Ct);

        // La política de respaldo (FallbackPolicy) pide un usuario autenticado también cuando el request no casa con ningún
        // endpoint: una ruta inexistente y un método no permitido responden 401 al anónimo, no 404 ni 405.
        Assert.Equal(HttpStatusCode.Unauthorized, invented.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, protectedRoute.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongMethod.StatusCode);

        // Control positivo: el mismo POST inexistente de un llamador autenticado sí deja su fila.
        using var authenticated = CreateClient(factory, tenant.OwnerUserId, tenant.TenantId);
        var control = await authenticated.PostAsJsonAsync(missingUrl, new { }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, control.StatusCode);

        Assert.Equal(1L, await EventuallyAsync(() => CountAsync(
            connectionString,
            "SELECT count(*) FROM platform.request_failures WHERE path = @path AND status_code = 404",
            ("path", missingUrl)), count => count >= 1));
        // La única fila es la del control: las tres anónimas (401, 401 y 401; la primera, con la misma ruta del control) no dejaron nada.
        Assert.Equal(
            1L,
            await CountAsync(connectionString, "SELECT count(*) FROM platform.request_failures"));
    }

    // Host propio, fuera del pool: la prueba deriva el host, que usa auth real (WithRealAuthentication), y la fábrica del pool guardaría ese host derivado todo el ensamblado.
    [Fact]
    public async Task AnAnonymousPostWithoutTheClientHeaderIsRejectedByCsrfWithoutARow()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var seeding = FactoryFor(connectionString);
        var tenant = await RegisterTenantAsync(seeding);
        await EnableDeveloperAsync(connectionString, tenant.TenantId);
        await EnableMessagingAsync(connectionString, tenant.TenantId);
        var member = await OwnerMembershipIdAsync(connectionString, tenant);
        using var factory = seeding.WithRealAuthentication();
        var (_, plaintext) = await SeedApiKeyAsync(connectionString, tenant.TenantId, member, OtherScope);
        var missingUrl = $"/api/v1/tenants/{tenant.TenantId}/no-existe";
        using var anonymous = factory.CreateClient();

        var withoutHeader = await anonymous.PostAsJsonAsync(missingUrl, new { }, Ct);
        anonymous.DefaultRequestHeaders.Add("X-Qep-Client", "web");
        var withHeader = await anonymous.PostAsJsonAsync(missingUrl, new { }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, withoutHeader.StatusCode);
        // Con el header cliente el CSRF deja pasar y la ruta no existe: la política de respaldo responde 401 al anónimo, no 404.
        Assert.Equal(HttpStatusCode.Unauthorized, withHeader.StatusCode);

        // Control positivo: una clave de API válida es autenticada; su 403 (le falta el alcance) sí deja fila.
        using var keyed = CreateExternalClient(factory, plaintext);
        var forbidden = await keyed.PostAsJsonAsync(ExternalMessagesUrl, new { }, Ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(1L, await EventuallyAsync(() => CountAsync(
            connectionString,
            "SELECT count(*) FROM platform.request_failures WHERE path = @path AND status_code = 403",
            ("path", ExternalMessagesUrl)), count => count >= 1));
        Assert.Equal(
            1L,
            await CountAsync(connectionString, "SELECT count(*) FROM platform.request_failures"));
    }

    private static async Task<long> EventuallyAsync(Func<Task<long>> read, Func<long, bool> done)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        var value = await read();
        while (!done(value) && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
            value = await read();
        }

        return value;
    }
}
