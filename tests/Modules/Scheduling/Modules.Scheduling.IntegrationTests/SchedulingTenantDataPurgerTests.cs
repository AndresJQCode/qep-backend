using System.Net;
using BuildingBlocks.Application;
using Microsoft.Extensions.DependencyInjection;
using Qep.Testing;
using static Modules.Scheduling.IntegrationTests.SchedulingApiHarness;

namespace Modules.Scheduling.IntegrationTests;

/// <summary>
/// Spec 2026-12-09 §2.3 (mensajería, tarea 5): el purgador de la Agenda deja sin filas lo de la empresa que se elimina y no toca nada
/// de la otra. Cada empresa tiene, sembrado por la API, su sede principal con un recurso, un servicio, una franja, un cierre, sus ajustes
/// guardados y una cita reservada, que abre su sesión y escribe su evento de historial.
/// </summary>
public sealed class SchedulingTenantDataPurgerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThePurgeLeavesNoSchedulingRowOfTheTenantAndKeepsTheOtherOne()
    {
        await using var database = await StartDatabaseAsync();
        var connectionString = database.GetConnectionString();
        using var factory = new QepApiFactory(connectionString);
        using var tenant = await SeedAsync(factory, "Consultorio Andino");
        using var witness = await SeedAsync(factory, "Consultorio Pacífico");
        using var scope = factory.Services.CreateScope();
        var purger = scope.ServiceProvider.GetServices<ITenantDataPurger>().Single(purger => purger.Source == "scheduling");
        var witnessBefore = await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.Id);
        var before = await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.Id);
        // Sin esto la prueba afirmaría ceros sobre tablas que nunca tuvieron filas.
        Assert.All(before, row => Assert.True(row.Value > 0, $"{row.Key} was not seeded"));

        var purged = await purger.PurgeAsync(tenant.Id, Ct);

        Assert.True(purged > 0);
        Assert.All(await TenantDataPurgerRows.OfAsync(connectionString, purger, tenant.Id), row => Assert.Equal(0, row.Value));
        Assert.Equal(witnessBefore, await TenantDataPurgerRows.OfAsync(connectionString, purger, witness.Id));
        Assert.Equal(0, await purger.PurgeAsync(tenant.Id, Ct));
    }

    private static async Task<SchedulingTenant> SeedAsync(QepApiFactory factory, string name)
    {
        var tenant = await NewTenantAsync(factory, name);
        var resource = await CreateResourceAsync(tenant, "Dra. Torres");
        var service = await CreateServiceAsync(tenant);
        var day = FutureMonday();
        await CreatedAsync(tenant.Admin, $"{tenant.Url}/blocks", OneOffBlockBody(day, [resource], [service]));
        // El cierre va otro día: un cierre sobre la franja de la cita la dejaría fuera de las reglas.
        var closed = NineOClock(day.AddDays(1));
        await CreatedAsync(
            tenant.Admin,
            $"{tenant.Url}/closures",
            new { resourceId = resource, startsAt = closed, endsAt = closed.AddHours(1), reason = "Capacitación" });

        var settings = await GetJsonAsync(tenant.Admin, $"{tenant.Url}/settings");
        var rules = new
        {
            confirmationMode = "Automatic",
            minNoticeMinutes = 120,
            horizonDays = 60,
            clientCancelCutoffHours = 24,
            reminderEnabled = false,
            reminderOffsetHours = 24,
        };
        var saved = await PutAsync(tenant.Admin, $"{tenant.Url}/settings", rules, VersionOf(settings));
        Assert.True(saved.IsSuccessStatusCode, await BodyAsync(saved));

        // Reservar abre la sesión de la franja y escribe la cita con su evento de historial.
        var booked = await PostAsync(
            tenant.Admin, $"{tenant.Url}/appointments", BookBody(service, NineOClock(day), await CreateCustomerAsync(tenant), resource), null);
        Assert.True(booked.StatusCode == HttpStatusCode.Created, await BodyAsync(booked));
        return tenant;
    }
}
