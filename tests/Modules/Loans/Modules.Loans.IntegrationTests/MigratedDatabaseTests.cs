using Npgsql;
using Qep.Testing;
using static Modules.Loans.IntegrationTests.LoansApiHarness;

namespace Modules.Loans.IntegrationTests;

/// <summary>
/// La base de cada prueba arranca de la imagen ya migrada (spec 2026-11-29, arranque rápido de las pruebas): el host de la prueba
/// encuentra el historial al día y no vuelve a correr las migraciones de los 33 módulos.
/// </summary>
public sealed class MigratedDatabaseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheDatabaseStartsWithEveryModuleMigratedBeforeAnyHostRuns()
    {
        await using var database = await StartDatabaseAsync();
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);

        // Sin host todavía: si las historias existen y tienen filas, la base vino migrada de la imagen. Son 32 esquemas con historia
        // propia (2026-11-29); se pide un piso y no el número exacto para que un módulo nuevo no rompa la prueba.
        await using var loans = new NpgsqlCommand("SELECT count(*) FROM loans.__ef_migrations_history", connection);
        Assert.True((long)(await loans.ExecuteScalarAsync(Ct))! > 0);
        await using var histories = new NpgsqlCommand(
            "SELECT count(*) FROM information_schema.tables WHERE table_name = '__ef_migrations_history'", connection);
        Assert.True((long)(await histories.ExecuteScalarAsync(Ct))! >= 30);
    }

    // Sobre overlay, la primera apertura de cada archivo lo copia a la capa del contenedor y una señal en esa espera da EINTR
    // (tarjeta 729). Se comprueba la condición que hace posible la falla, no la falla, que es rara.
    [Fact]
    public async Task TheDatabaseFilesAreNotOnAnOverlayFilesystem()
    {
        await using var database = await StartDatabaseAsync();
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SHOW data_directory", connection);
        var dataDirectory = (string)(await command.ExecuteScalarAsync(Ct))!;
        var mounts = await database.ExecAsync(["cat", "/proc/mounts"], Ct);
        Assert.Equal(0, mounts.ExitCode);

        var (mountPoint, type) = MountHolding(mounts.Stdout, dataDirectory);

        // Cualquier variante: también fuse.fuse-overlayfs, que es la de un motor sin privilegios.
        Assert.False(
            type.Contains("overlay", StringComparison.Ordinal),
            $"{dataDirectory} is on the {type} filesystem mounted at {mountPoint}.");
    }

    // El montaje más específico que contiene la ruta. Cada línea de /proc/mounts es "origen punto tipo opciones ...".
    private static (string MountPoint, string Type) MountHolding(string mounts, string path) =>
        mounts.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' '))
            .Select(fields => (MountPoint: fields[1], Type: fields[2]))
            .Where(mount => mount.MountPoint == "/" || path == mount.MountPoint
                || path.StartsWith(mount.MountPoint + "/", StringComparison.Ordinal))
            .OrderByDescending(mount => mount.MountPoint.Length)
            .First();

    // La imagen sobrevive a la corrida que la construyó: si no, cada proyecto la volvería a construir.
    [Fact]
    public async Task TheImageOutlivesTheTestcontainersSession()
    {
        await using var database = await StartDatabaseAsync();
        var image = database.Image.FullName;

        var labels = await DockerLabelsAsync(image);

        Assert.StartsWith(MigratedPostgres.Repository + ":", image, StringComparison.Ordinal);
        Assert.All(
            labels.Where(label => label.Key.StartsWith("org.testcontainers", StringComparison.Ordinal)),
            label => Assert.Equal(MigratedPostgres.Repository, label.Value));
    }

    private static async Task<Dictionary<string, string>> DockerLabelsAsync(string image)
    {
        var start = new System.Diagnostics.ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "image", "inspect", image, "--format", "{{json .Config.Labels}}" })
        {
            start.ArgumentList.Add(argument);
        }

        if (MigratedPostgres.CliDockerHost(Environment.GetEnvironmentVariable("DOCKER_HOST")) is { } cliHost)
        {
            start.Environment["DOCKER_HOST"] = cliHost;
        }

        using var process = System.Diagnostics.Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(output) ?? [];
    }

    [Fact]
    public async Task AHostOverTheMigratedDatabaseStillServesTheApi()
    {
        await using var database = await StartDatabaseAsync();
        await using var factory = new QepApiFactory(database.GetConnectionString());
        await SeedTenantAsync(factory);
        using var client = CreateReader(factory);

        var response = await client.GetAsync(LoansUrl(), Ct);

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void TheImageTagFollowsTheProductionAssembliesAndNothingElse()
    {
        var directory = Directory.CreateTempSubdirectory("qep-migrated-tag-");
        try
        {
            File.WriteAllBytes(Path.Combine(directory.FullName, "Api.dll"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(directory.FullName, "Modules.Loans.Infrastructure.dll"), [4, 5]);
            File.WriteAllBytes(Path.Combine(directory.FullName, "Modules.Loans.IntegrationTests.dll"), [6]);
            File.WriteAllBytes(Path.Combine(directory.FullName, "xunit.core.dll"), [7]);
            var tag = MigratedPostgres.TagFor(directory.FullName);

            // Un assembly de pruebas o de terceros no cambia la base: no rehace la imagen.
            File.WriteAllBytes(Path.Combine(directory.FullName, "Modules.Loans.IntegrationTests.dll"), [8]);
            File.WriteAllBytes(Path.Combine(directory.FullName, "xunit.core.dll"), [9]);
            Assert.Equal(tag, MigratedPostgres.TagFor(directory.FullName));

            // Uno de producción, sí: puede traer una migración o una semilla de arranque.
            File.WriteAllBytes(Path.Combine(directory.FullName, "Modules.Loans.Infrastructure.dll"), [4, 6]);
            Assert.NotEqual(tag, MigratedPostgres.TagFor(directory.FullName));
            Assert.Matches("^[0-9a-f]{16}$", tag);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Testcontainers lee `npipe://./pipe/kiri`; el CLI de docker, sólo `npipe:////./pipe/kiri`. Lo demás se hereda tal cual.
    [Theory]
    [InlineData("npipe://./pipe/kiri", "npipe:////./pipe/kiri")]
    [InlineData("npipe:////./pipe/kiri", null)]
    [InlineData("tcp://localhost:2375", null)]
    [InlineData(null, null)]
    public void TheDockerCliGetsTheNamedPipeInItsOwnForm(string? dockerHost, string? expected)
    {
        Assert.Equal(expected, MigratedPostgres.CliDockerHost(dockerHost));
    }
}
