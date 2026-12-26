using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Qep.Testing;

/// <summary>
/// El Postgres de cada prueba de integración, arrancado desde una imagen local con la base ya migrada (spec 2026-11-29, arranque
/// rápido de las pruebas). Migrar los 33 módulos costaba ~10 s por prueba; la imagen se construye una vez por cada versión del
/// código de producción y cada prueba sigue teniendo su propio contenedor (decisión del owner: aislamiento sobre velocidad).
///
/// La base de la imagen es la que deja un primer arranque del host en Development (migraciones y semillas de arranque); el host
/// de la prueba vuelve a correr su arranque sobre ella, y como es idempotente sólo revisa el historial. Las pruebas que necesitan
/// una base vacía (las de migración, las réplicas a mano, las de semillas) no pasan por acá.
///
/// Se compila dentro de cada proyecto <c>*.IntegrationTests</c> desde <c>tests/Directory.Build.props</c>.
/// <c>QEP_TEST_POSTGRES_MIGRATED=0</c> vuelve al camino de antes: imagen vacía y el host migra.
/// </summary>
internal static class MigratedPostgres
{
    internal const string BaseImage = "postgres:18-alpine";
    internal const string Repository = "qep-postgres-migrada";
    internal const string Database = "qep";
    internal const string Username = "qep";
    internal const string Password = "qep-integration";

    // Sube cuando cambia la forma de construir la imagen: invalida las que ya existen.
    private const string Recipe = "2";

    // Fuera del VOLUME de la imagen base (/var/lib/postgresql): docker commit no guarda lo que está en un volumen. La imagen
    // migrada la declara como volumen propio al hacer el commit (tarjeta 729): en la capa de sólo lectura de overlayfs, la primera
    // apertura de cada archivo lo copia, y una señal de Postgres en esa espera da «Interrupted system call».
    private const string DataDirectory = "/var/lib/qep/pgdata";

    private static readonly TimeSpan BuildLockTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StaleImageAge = TimeSpan.FromDays(3);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ImageCache Shared = new();

    internal static bool Enabled =>
        !string.Equals(Environment.GetEnvironmentVariable("QEP_TEST_POSTGRES_MIGRATED"), "0", StringComparison.Ordinal);

    /// <summary>
    /// Arranca un Postgres para una prueba. <paramref name="migrate"/> arranca y apaga la factoría del harness sobre la cadena que
    /// recibe: sólo se usa la vez que hay que construir la imagen. <paramref name="configure"/> ajusta el contenedor antes de
    /// arrancarlo (las pruebas del puerto repetido lo fijan). <paramref name="cache"/> es de qué imagen arranca: sólo la prueba de
    /// la migración rota pasa una propia, para que su fallo no quede guardado para las demás.
    /// </summary>
    internal static async Task<PostgreSqlContainer> StartAsync(
        Func<string, Task> migrate,
        CancellationToken cancellationToken,
        Func<PostgreSqlBuilder, PostgreSqlBuilder>? configure = null,
        ImageCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(migrate);
        var image = cache is not null || Enabled ? await (cache ?? Shared).ResolveAsync(migrate, cancellationToken) : BaseImage;
        return await StartVerifiedAsync(
            create: () =>
            {
                var builder = new PostgreSqlBuilder(image)
                    .WithDatabase(Database)
                    .WithUsername(Username)
                    .WithPassword(Password);
                return (configure?.Invoke(builder) ?? builder).Build();
            },
            start: (container, token) => container.StartWithCleanPoolAsync(token),
            verify: AnswersPostgresAsync,
            describe: DescribeAsync,
            dispose: container => container.DisposeAsync(),
            attempts: 2,
            cancellationToken);
    }

    /// <summary>Tope de la comprobación del puerto publicado: un Postgres sano contesta el <c>SELECT 1</c> en milisegundos.</summary>
    internal static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// El núcleo, sin Docker (tarjeta 579). La espera de listo de Testcontainers para Postgres es un <c>pg_isready</c> que corre
    /// <b>dentro</b> del contenedor (por exec) y no pasa por el puerto publicado del host: un puerto que no llega al Postgres (en la
    /// suite completa del Mac se vio <c>Received unknown response H for SSLRequest</c>, un servidor HTTP contestando) no se detecta
    /// al arrancar y la prueba cae en su primer contacto con la base. Acá, tras arrancar, <paramref name="verify"/> se conecta por el
    /// puerto publicado; si falla, el intento queda en el reporte (excepción, puerto y estado), el contenedor se suelta y se arranca
    /// uno nuevo, una sola vez. Si todos fallan, el reporte de cada intento viaja en la excepción. Un fallo de
    /// <paramref name="start"/> no se reintenta (ya lo trata Testcontainers y se quiere ver tal cual), pero el contenedor se suelta.
    /// </summary>
    internal static async Task<T> StartVerifiedAsync<T>(
        Func<T> create,
        Func<T, CancellationToken, Task> start,
        Func<T, CancellationToken, Task> verify,
        Func<T, Task<string>> describe,
        Func<T, ValueTask> dispose,
        int attempts,
        CancellationToken cancellationToken,
        Action<string>? report = null)
    {
        // Un intento fallido que el siguiente repara también queda a la vista: sin esto el reporte sólo existía si fallaban todos y el
        // flake que el reintento tapa nunca dejaba rastro. Por defecto va a la salida de error del proceso de pruebas.
        report ??= line => Console.Error.WriteLine(line);
        var failures = new StringBuilder();
        Exception? last = null;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            var container = create();
            try
            {
                await start(container, cancellationToken);
            }
            catch
            {
                // Un fallo (o cancelación) de start no se reintenta, pero el contenedor a medio arrancar se suelta siempre.
                await SafeDisposeAsync(container, dispose);
                throw;
            }

            try
            {
                await verify(container, cancellationToken);
                return container;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await SafeDisposeAsync(container, dispose);
                throw;
            }
            catch (Exception exception)
            {
                last = exception;
                var attemptReport = new StringBuilder();
                attemptReport.AppendLine(CultureInfo.InvariantCulture, $"--- Intento {attempt} de {attempts}: {exception.GetType().Name}: {exception.Message}");
                try
                {
                    attemptReport.AppendLine(await describe(container));
                }
                catch (Exception describeException)
                {
                    attemptReport.AppendLine(CultureInfo.InvariantCulture, $"(no se pudo describir el contenedor: {describeException.Message})");
                }

                failures.Append(attemptReport);
                report($"[MigratedPostgres] {attemptReport.ToString().TrimEnd()}");
                await SafeDisposeAsync(container, dispose);
            }
        }

        throw new InvalidOperationException(
            $"The test Postgres started but its published port did not answer Postgres after {attempts} attempts "
            + $"(limit per attempt {VerifyTimeout.TotalSeconds:0} s).\n{failures}",
            last);
    }

    private static async Task SafeDisposeAsync<T>(T container, Func<T, ValueTask> dispose)
    {
        try
        {
            await dispose(container);
        }
        catch
        {
            // Soltar un contenedor que ya falló no debe tapar la causa original.
        }
    }

    // Un SELECT 1 por el puerto publicado, con el mismo camino que usará el host de la prueba. Sin pool: no deja conexiones que
    // sobrevivan al contenedor si se lo cambia. El tope propio se vuelve fallo del intento (OperationCanceledException sin que el
    // llamador haya cancelado), no cancelación de la prueba.
    private static async Task AnswersPostgresAsync(PostgreSqlContainer container, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(VerifyTimeout);
        var connectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Pooling = false }.ConnectionString;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(limit.Token);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        await command.ExecuteScalarAsync(limit.Token);
    }

    private static Task<string> DescribeAsync(PostgreSqlContainer container) =>
        Task.FromResult($"host {container.Hostname}, puerto publicado {container.GetMappedPublicPort(5432)}, estado {container.State}, contenedor {container.Id}");

    /// <summary>
    /// La etiqueta de la imagen para los assemblies de <paramref name="directory"/>: los de producción (Api, Bootstrapper,
    /// BuildingBlocks y los módulos que no son de pruebas) más la imagen base y la receta. Un cambio en cualquiera puede traer una
    /// migración o una semilla de arranque; uno en las pruebas o en un paquete de terceros, no.
    /// </summary>
    internal static string TagFor(string directory)
    {
        var assemblies = Directory.GetFiles(directory, "*.dll")
            .Where(path => IsProductionAssembly(Path.GetFileName(path)))
            .Order(StringComparer.Ordinal)
            .ToList();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes($"{BaseImage}|{Recipe}|{DataDirectory}"));
        foreach (var path in assemblies)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(path)));
            hash.AppendData(File.ReadAllBytes(path));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }

    private static bool IsProductionAssembly(string fileName)
    {
        if (fileName.Contains("Tests", StringComparison.Ordinal) || fileName.Contains(".Eval", StringComparison.Ordinal))
        {
            return false;
        }

        return fileName is "Api.dll" or "Bootstrapper.dll"
            || fileName.StartsWith("BuildingBlocks.", StringComparison.Ordinal)
            || fileName.StartsWith("Modules.", StringComparison.Ordinal);
    }

    /// <summary>
    /// La imagen migrada ya resuelta en este proceso, o por qué no se pudo construir. Sin <paramref name="tag"/> es la del código
    /// de producción del assembly de pruebas (<see cref="TagFor"/>).
    /// </summary>
    internal sealed class ImageCache(string? tag = null)
    {
        private string? _image;

        // Una construcción que falló no se reintenta en este proceso: cada prueba volvería a pagar un arranque con migraciones para
        // fallar igual. Las demás reciben la misma causa al instante.
        private Exception? _buildFailure;

        internal async Task<string> ResolveAsync(Func<string, Task> migrate, CancellationToken cancellationToken)
        {
            if (_image is { } known)
            {
                return known;
            }

            await Gate.WaitAsync(cancellationToken);
            try
            {
                if (_image is { } built)
                {
                    return built;
                }

                if (_buildFailure is { } failure)
                {
                    throw new InvalidOperationException(
                        $"{Repository} could not be built earlier in this run; set QEP_TEST_POSTGRES_MIGRATED=0 to test without it.", failure);
                }

                var image = tag ?? $"{Repository}:{TagFor(AppContext.BaseDirectory)}";
                try
                {
                    if (!await ExistsAsync(image, cancellationToken))
                    {
                        // Otro proceso (otro proyecto de pruebas, otra sesión) puede estar construyendo la misma: se espera su candado.
                        using var buildLock = await AcquireBuildLockAsync(image, cancellationToken);
                        if (!await ExistsAsync(image, cancellationToken))
                        {
                            await BuildAsync(image, migrate, cancellationToken);
                            await RemoveStaleImagesAsync(image, cancellationToken);
                        }
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    _buildFailure = exception;
                    throw;
                }

                _image = image;
                return image;
            }
            finally
            {
                Gate.Release();
            }
        }
    }

    private static async Task BuildAsync(string image, Func<string, Task> migrate, CancellationToken cancellationToken)
    {
        var seed = new PostgreSqlBuilder(BaseImage)
            .WithDatabase(Database)
            .WithUsername(Username)
            .WithPassword(Password)
            .WithEnvironment("PGDATA", DataDirectory)
            .Build();
        await using (seed)
        {
            await seed.StartWithCleanPoolAsync(cancellationToken);
            await migrate(seed.GetConnectionString());

            // Apagado limpio antes del commit. Con docker stop la base queda marcada como no cerrada y cada contenedor de la imagen
            // hace recuperación al arrancar (22 s en vez de 0,6 s, medido el 2026-11-29).
            await ExecAsync(seed, ["psql", "-U", Username, "-d", Database, "-c", "CHECKPOINT"], cancellationToken);
            // Postgres es el proceso 1: al apagarse se lleva el contenedor y Docker mata este exec (137). Lo que cuenta es el log.
            await seed.ExecAsync(["gosu", "postgres", "pg_ctl", "stop", "-D", DataDirectory, "-m", "fast", "-w"], cancellationToken);
            await WaitForCleanShutdownAsync(seed.Id, cancellationToken);
            // El VOLUME se declara sólo en el commit: la semilla escribe en su capa y cada contenedor de la imagen recibe la carpeta
            // copiada en un volumen anónimo antes de arrancar, fuera de overlayfs.
            await DockerAsync(
                ["commit", "--change", $"VOLUME {DataDirectory}", .. await UnclaimedLabelsAsync(seed.Id, cancellationToken), seed.Id, image],
                cancellationToken);
        }
    }

    // docker commit copia las etiquetas del contenedor, y Ryuk borra al cerrar el proceso todo lo que lleva la de su sesión: la
    // imagen se perdía con la corrida que la construyó (2026-11-29). Cada etiqueta de Testcontainers queda con un valor fijo.
    private static async Task<List<string>> UnclaimedLabelsAsync(string containerId, CancellationToken cancellationToken)
    {
        var json = (await DockerAsync(["inspect", containerId, "--format", "{{json .Config.Labels}}"], cancellationToken)).Output;
        var labels = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
        var changes = new List<string>();
        foreach (var key in labels.Keys.Where(key => key.StartsWith("org.testcontainers", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            changes.Add("--change");
            changes.Add($"LABEL {key}={Repository}");
        }

        return changes;
    }

    private static async Task WaitForCleanShutdownAsync(string containerId, CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        while ((await DockerAsync(["inspect", containerId, "--format", "{{.State.Running}}"], cancellationToken)).Output.Trim() == "true")
        {
            if (waited.Elapsed > TimeSpan.FromMinutes(1))
            {
                throw new InvalidOperationException($"Building {Repository}: Postgres did not stop within a minute.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
        }

        var logs = await DockerAsync(["logs", "--tail", "5", containerId], cancellationToken, throwOnError: false, mergeError: true);
        if (!logs.Output.Contains("database system is shut down", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Building {Repository}: Postgres did not shut down cleanly: {logs.Output.Trim()}");
        }
    }

    private static async Task ExecAsync(PostgreSqlContainer container, IList<string> command, CancellationToken cancellationToken)
    {
        var result = await container.ExecAsync(command, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Building {Repository}: '{string.Join(' ', command)}' exited with {result.ExitCode}: {result.Stderr.Trim()}");
        }
    }

    private static async Task<bool> ExistsAsync(string image, CancellationToken cancellationToken) =>
        (await DockerAsync(["image", "inspect", image, "--format", "{{.Id}}"], cancellationToken, throwOnError: false)).ExitCode == 0;

    // Sólo las de este repositorio de imágenes, viejas y sin uso: un contenedor que la usa hace fallar el rm, y se deja.
    private static async Task RemoveStaleImagesAsync(string current, CancellationToken cancellationToken)
    {
        var listing = await DockerAsync(
            ["images", Repository, "--format", "{{.Repository}}:{{.Tag}}|{{.CreatedAt}}"], cancellationToken, throwOnError: false);
        foreach (var line in listing.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|');
            if (parts.Length != 2 || parts[0] == current)
            {
                continue;
            }

            // CreatedAt viene como "2026-11-29 14:10:47 -0500 -05": basta con la fecha y la hora.
            if (DateTime.TryParse(parts[1][..Math.Min(19, parts[1].Length)], CultureInfo.InvariantCulture, DateTimeStyles.None, out var created)
                && DateTime.Now - created > StaleImageAge)
            {
                await DockerAsync(["image", "rm", parts[0]], cancellationToken, throwOnError: false);
            }
        }
    }

    private static async Task<FileStream> AcquireBuildLockAsync(string image, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(Path.GetTempPath(), Repository);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, image.Replace(':', '-') + ".lock");
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (waited.Elapsed < BuildLockTimeout)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }
    }

    // mergeError: docker logs escribe en stderr lo que el contenedor escribió en stderr, y Postgres loguea ahí.
    private static async Task<(int ExitCode, string Output)> DockerAsync(
        IReadOnlyList<string> arguments, CancellationToken cancellationToken, bool throwOnError = true, bool mergeError = false)
    {
        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (CliDockerHost(Environment.GetEnvironmentVariable("DOCKER_HOST")) is { } cliHost)
        {
            start.Environment["DOCKER_HOST"] = cliHost;
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"Building {Repository}: could not start the docker CLI.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (throwOnError && process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Building {Repository}: 'docker {string.Join(' ', arguments)}' exited with {process.ExitCode}: {(await error).Trim()}");
        }

        return (process.ExitCode, mergeError ? await output + await error : await output);
    }

    // Un named pipe en DOCKER_HOST se escribe distinto para cada cliente: Testcontainers (Docker.DotNet) sólo acepta
    // `npipe://./pipe/<nombre>` y el CLI de docker sólo `npipe:////./pipe/<nombre>`. `scripts/test-feature.ps1 -Engine Kiri`
    // pone la forma de Testcontainers; el CLI que llama esta clase recibe la suya. Null: el CLI hereda el entorno tal cual.
    internal static string? CliDockerHost(string? dockerHost)
    {
        const string testcontainersForm = "npipe://./";
        return dockerHost is not null && dockerHost.StartsWith(testcontainersForm, StringComparison.OrdinalIgnoreCase)
            ? "npipe:////./" + dockerHost[testcontainersForm.Length..]
            : null;
    }
}
