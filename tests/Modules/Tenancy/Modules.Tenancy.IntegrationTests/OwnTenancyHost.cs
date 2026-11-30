using Microsoft.AspNetCore.Mvc.Testing;
using static Modules.Tenancy.IntegrationTests.TenancyTestDatabase;

namespace Modules.Tenancy.IntegrationTests;

/// <summary>
/// El host y la base de una clase que usa otra fábrica que la del pool (<c>TenantModulesApiTests</c> y
/// <c>WarehouseRoleTemplatesTests</c>: operador, stub de auth y concesión de módulos fijados): un par del pool tiene un solo
/// host, con <see cref="TenancyApiFactory"/>, así que estas clases siguen con base y host propios, como antes del pool. Lo
/// demás es lo de <see cref="SharedTenancyHost"/>: la primera prueba crea el host con <see cref="Factory{TFactory}"/> y las
/// siguientes reciben el mismo.
/// </summary>
public sealed class OwnTenancyHost : IAsyncLifetime
{
    private readonly Lock _gate = new();
    private TestDatabase? _database;
    private WebApplicationFactory<Program>? _factory;

    internal TestDatabase Database =>
        _database ?? throw new InvalidOperationException("The shared host has not been initialized.");

    /// <summary>El host de la clase. La primera prueba que lo pide lo crea con <paramref name="create"/>; las
    /// siguientes reciben el mismo.</summary>
    internal TFactory Factory<TFactory>(Func<string, TFactory> create)
        where TFactory : WebApplicationFactory<Program>
    {
        ArgumentNullException.ThrowIfNull(create);
        lock (_gate)
        {
            _factory ??= create(Database.GetConnectionString());
            return (TFactory)_factory;
        }
    }

    public async ValueTask InitializeAsync() => _database = await StartDatabaseAsync();

    public async ValueTask DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }
    }
}
