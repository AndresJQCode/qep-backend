using Npgsql;
using Testcontainers.PostgreSql;

namespace Qep.Testing;

/// <summary>
/// Arranca un Postgres de prueba con el pool de su cadena vacío (tarjeta 727). Npgsql guarda un pool por cadena y por proceso, y el
/// puerto publicado es lo único que distingue un contenedor de otro: con un puerto repetido, el host nuevo recibe una conexión del
/// contenedor borrado y falla al migrar con <c>SocketException</c> 10053. Al volver <c>StartAsync</c> el puerto ya es de este
/// contenedor, así que lo que el pool guarde con esa cadena es de uno anterior.
///
/// Todo contenedor de Postgres de pruebas arranca por acá; lo exige <c>IntegrationTestPostgresStartupTests</c> (ArchitectureTests).
///
/// Se compila dentro de cada proyecto <c>*.IntegrationTests</c> desde <c>tests/Directory.Build.props</c>, y en
/// <c>Bootstrapper.UnitTests</c> desde su csproj.
/// </summary>
internal static class PostgresContainerStartup
{
    internal static async Task StartWithCleanPoolAsync(this PostgreSqlContainer container, CancellationToken cancellationToken)
    {
        await container.StartAsync(cancellationToken);
        // Sin abrir la conexión: ClearPool sólo usa su cadena, la misma que las factorías le pasan al host.
        await using var connection = new NpgsqlConnection(container.GetConnectionString());
        NpgsqlConnection.ClearPool(connection);
    }
}
