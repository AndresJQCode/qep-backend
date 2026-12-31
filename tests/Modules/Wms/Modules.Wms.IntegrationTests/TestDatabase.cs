using Npgsql;
using Testcontainers.PostgreSql;

namespace Modules.Wms.IntegrationTests;

/// <summary>La base de una prueba en el servidor compartido (<see cref="WmsTestDatabase"/>).</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private readonly PostgreSqlContainer _server;
    private readonly string _name;

    internal TestDatabase(PostgreSqlContainer server, string name)
    {
        _server = server;
        _name = name;
    }

    /// <summary>La base es de un par del pool: la borra el pool al descartar el par, y <see cref="DisposeAsync"/> no hace
    /// nada.</summary>
    internal bool OwnedByPool { get; set; }

    /// <summary>El cupo de host propio que tomó la base; se suelta al borrarla.</summary>
    internal IDisposable? Slot { get; set; }

    public string GetConnectionString() => WmsTestDatabase.ConnectionStringFor(_server, _name);

    public async ValueTask DisposeAsync()
    {
        if (OwnedByPool)
        {
            return;
        }

        try
        {
            NpgsqlConnection.ClearPool(new NpgsqlConnection(GetConnectionString()));
            await WmsTestDatabase.ExecuteAdminAsync(_server, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
        }
        finally
        {
            Slot?.Dispose();
        }
    }
}
