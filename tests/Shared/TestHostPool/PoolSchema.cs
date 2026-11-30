using System.Globalization;
using System.Text;
using Npgsql;
using Respawn;
using Respawn.Graph;

namespace Qep.Testing;

/// <summary>
/// Lo que la limpieza de <see cref="TestHostPool{TFactory}"/> necesita saber de la base, armado una vez sobre la base de un par
/// recien creado: las tablas que la plantilla trae sembradas (geografia, parametros legales, historiales de migracion…), con sus
/// filas; el <see cref="Respawner"/> que borra las demas; el SQL que devuelve las secuencias a su valor de la plantilla; y la huella
/// del esquema (un hash de las definiciones de relaciones, columnas, triggers, funciones, restricciones e indices), porque Respawn borra filas y no deshace un
/// <c>CREATE TRIGGER</c> que una prueba deje puesto.
/// </summary>
internal sealed class PoolSchema(
    Respawner respawner,
    string baselineSql,
    IReadOnlyDictionary<string, long> baseline,
    string restoreSequencesSql,
    string seededHashSql)
{
    // Las claves con «:» no son tablas: una tabla es esquema.tabla. Cada clase de objeto da un hash (los primeros 64 bits del md5 de
    // sus definiciones, ordenadas) y no su cuenta: un renombre de columna, un ALTER COLUMN … TYPE, un DISABLE TRIGGER o un CREATE OR
    // REPLACE FUNCTION dejan la misma cuenta, y el par volvia roto sin descarte (Siigo, 2026-11-30: dos pruebas renombraban
    // quotations.orders.invoice_number y las siguientes daban 500). Nada lleva OID: el mismo esquema da el mismo hash en cada clon.
    // Columnas: nombre, tipo, nulabilidad y default. Triggers: estado (habilitado o no) y definicion. Funciones: firma y hash del
    // cuerpo. Restricciones e indices: su definicion.
    private const string FingerprintSql =
        """
        SELECT 'schema:relations', ('x' || substr(md5(coalesce(string_agg(
                n.nspname || '.' || c.relname || ':' || c.relkind::text,
                E'\n' ORDER BY n.nspname, c.relname), '')), 1, 16))::bit(64)::bigint
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_toast%'
              AND n.nspname NOT LIKE 'pg\_temp%'
        UNION ALL
        SELECT 'schema:columns', ('x' || substr(md5(coalesce(string_agg(
                n.nspname || '.' || c.relname || '.' || a.attname || ':' || format_type(a.atttypid, a.atttypmod) || ':'
                    || a.attnotnull::text || ':' || coalesce(pg_get_expr(d.adbin, d.adrelid), ''),
                E'\n' ORDER BY n.nspname, c.relname, a.attnum), '')), 1, 16))::bit(64)::bigint
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
            WHERE a.attnum > 0 AND NOT a.attisdropped AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_toast%'
              AND n.nspname NOT LIKE 'pg\_temp%'
        UNION ALL
        SELECT 'schema:triggers', ('x' || substr(md5(coalesce(string_agg(
                n.nspname || '.' || c.relname || '.' || t.tgname || ':' || t.tgenabled::text || ':' || pg_get_triggerdef(t.oid),
                E'\n' ORDER BY n.nspname, c.relname, t.tgname), '')), 1, 16))::bit(64)::bigint
            FROM pg_trigger t
            JOIN pg_class c ON c.oid = t.tgrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE NOT t.tgisinternal
        UNION ALL
        SELECT 'schema:functions', ('x' || substr(md5(coalesce(string_agg(
                n.nspname || '.' || p.proname || '(' || pg_get_function_identity_arguments(p.oid) || '):'
                    || md5(coalesce(p.prosrc, '')),
                E'\n' ORDER BY n.nspname, p.proname, pg_get_function_identity_arguments(p.oid)), '')), 1, 16))::bit(64)::bigint
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
        UNION ALL
        SELECT 'schema:constraints', ('x' || substr(md5(coalesce(string_agg(
                n.nspname || '.' || coalesce(r.relname, '') || '.' || c.conname || ':' || pg_get_constraintdef(c.oid),
                E'\n' ORDER BY n.nspname, r.relname, c.conname), '')), 1, 16))::bit(64)::bigint
            FROM pg_constraint c
            JOIN pg_namespace n ON n.oid = c.connamespace
            LEFT JOIN pg_class r ON r.oid = c.conrelid
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema')
        UNION ALL
        SELECT 'schema:indexes', ('x' || substr(md5(coalesce(string_agg(
                n.nspname || '.' || c.relname || ':' || pg_get_indexdef(i.indexrelid),
                E'\n' ORDER BY n.nspname, c.relname), '')), 1, 16))::bit(64)::bigint
            FROM pg_index i
            JOIN pg_class c ON c.oid = i.indexrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_toast%'
              AND n.nspname NOT LIKE 'pg\_temp%'
        """;

    public Respawner Respawner { get; } = respawner;

    /// <summary>Cuenta las filas de cada tabla (las particiones cuentan en su tabla raiz) y la huella del esquema.</summary>
    public string BaselineSql { get; } = baselineSql;

    /// <summary>Lo que <see cref="BaselineSql"/> tiene que dar en un par listo: las filas de las tablas sembradas, por
    /// <c>esquema.tabla</c> (las que faltan valen 0), y la huella del esquema.</summary>
    public IReadOnlyDictionary<string, long> Baseline { get; } = baseline;

    public string RestoreSequencesSql { get; } = restoreSequencesSql;

    /// <summary>
    /// Un hash del contenido de cada tabla sembrada (sus filas como texto, ordenadas), por <c>esquema.tabla</c>. La cuenta de filas
    /// no ve una fila sembrada editada (un pais renombrado, un parametro o un rol cambiado) y la limpieza no la deshace: el par la
    /// compara al prestar contra lo que dio al crearse. Se toma por par y no de la plantilla, por si el arranque de un host escribe
    /// algo propio en una tabla sembrada.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> HashSeededTablesAsync(string connectionString)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (seededHashSql.Length == 0)
        {
            return hashes;
        }

        await using var connection = new NpgsqlConnection(CleanupConnectionString(connectionString));
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(seededHashSql, connection);
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        while (await reader.ReadAsync(CancellationToken.None))
        {
            hashes[reader.GetString(0)] = reader.GetString(1);
        }

        return hashes;
    }

    public static async Task<PoolSchema> BuildAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(CancellationToken.None);

        var relations = new List<(string Schema, string Name, string? RootSchema, string? RootName)>();
        await using (var command = new NpgsqlCommand(
            """
            SELECT n.nspname, c.relname,
                   CASE WHEN c.relispartition THEN rn.nspname END,
                   CASE WHEN c.relispartition THEN r.relname END
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            LEFT JOIN pg_class r ON r.oid = pg_partition_root(c.oid)
            LEFT JOIN pg_namespace rn ON rn.oid = r.relnamespace
            WHERE c.relkind IN ('r', 'p')
              AND n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND n.nspname NOT LIKE 'pg\_toast%'
              AND n.nspname NOT LIKE 'pg\_temp%'
            ORDER BY 1, 2
            """,
            connection))
        await using (var reader = await command.ExecuteReaderAsync(CancellationToken.None))
        {
            while (await reader.ReadAsync(CancellationToken.None))
            {
                relations.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        var roots = relations.Where(relation => relation.RootName is null).ToList();
        var countSql = string.Join(
            "\nUNION ALL\n",
            roots.Select(relation =>
                $"SELECT '{Key(relation.Schema, relation.Name).Replace("'", "''", StringComparison.Ordinal)}', count(*) "
                + $"FROM {Quote(relation.Schema)}.{Quote(relation.Name)}"));
        var counts = await CountRowsAsync(connectionString, countSql);
        var seeded = counts.Where(count => count.Value > 0).ToDictionary(count => count.Key, count => count.Value);

        // Una particion se ignora junto con su raiz. El historial de migraciones de cada esquema siempre trae filas, pero se nombra
        // igual: borrarlo haria que el host quisiera volver a migrar.
        var ignored = relations
            .Where(relation =>
                seeded.ContainsKey(Key(relation.RootSchema ?? relation.Schema, relation.RootName ?? relation.Name))
                || relation.Name.Contains("migrations_history", StringComparison.OrdinalIgnoreCase)
                || relation.Name.Equals("__EFMigrationsHistory", StringComparison.Ordinal))
            .Select(relation => new Table(relation.Schema, relation.Name))
            .ToArray();

        var respawner = await Respawner.CreateAsync(connection, new RespawnerOptions
        {
            DbAdapter = DbAdapter.Postgres,
            SchemasToInclude = relations.Select(relation => relation.Schema).Distinct(StringComparer.Ordinal).ToArray(),
            TablesToIgnore = ignored,
            CommandTimeout = 120,
            // DELETE y no el TRUNCATE … CASCADE por defecto: casi todas las tablas estan vacias (DELETE no cuesta nada y TRUNCATE
            // recrea los archivos de cada una), y CASCADE vaciaria en silencio una tabla sembrada que apunte a una borrada.
            FormatDeleteStatement = table => $"DELETE FROM {table.GetFullName('"')};",
        });

        // Visible con -- xUnit.DiagnosticMessages=true: que tablas conserva la limpieza, por si una prueba depende de otra.
        Xunit.TestContext.Current.SendDiagnosticMessage(
            $"test-host-pool: {roots.Count} tables, {seeded.Count} kept as seeded: "
            + string.Join(", ", seeded.Select(count => $"{count.Key}={count.Value}")));

        var baselineSql = countSql + "\nUNION ALL\n" + FingerprintSql;
        var baseline = new Dictionary<string, long>(seeded, StringComparer.Ordinal);
        foreach (var entry in await CountRowsAsync(connectionString, FingerprintSql))
        {
            baseline[entry.Key] = entry.Value;
        }

        // Las filas de la raiz incluyen las de sus particiones. md5 de un string_agg ordenado: el mismo contenido da el mismo hash
        // en cualquier par, y una tabla vacia no entra (no es sembrada).
        var seededHashSql = string.Join(
            "\nUNION ALL\n",
            roots
                .Where(relation => seeded.ContainsKey(Key(relation.Schema, relation.Name)))
                .Select(relation =>
                    $"SELECT '{Key(relation.Schema, relation.Name).Replace("'", "''", StringComparison.Ordinal)}', "
                    + "md5(coalesce(string_agg(t::text, E'\\n' ORDER BY t::text), '')) "
                    + $"FROM {Quote(relation.Schema)}.{Quote(relation.Name)} t"));

        return new PoolSchema(
            respawner, baselineSql, baseline, await RestoreSequencesSqlAsync(connection), seededHashSql);
    }

    public static async Task<Dictionary<string, long>> CountRowsAsync(string connectionString, string countSql)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(countSql, connection);
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        while (await reader.ReadAsync(CancellationToken.None))
        {
            counts[reader.GetString(0)] = reader.GetInt64(1);
        }

        return counts;
    }

    // Sin pool (no deja conexiones con estos timeouts para el host) y con lock_timeout: una transaccion que la prueba dejo
    // abierta hace fallar la limpieza en vez de colgarla.
    public static string CleanupConnectionString(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            ApplicationName = "test-host-pool",
            Options = "-c lock_timeout=10000 -c statement_timeout=120000",
        }.ConnectionString;

    /// <summary>Borra la base de un par descartado o sobrante, desde la base <c>postgres</c> del mismo servidor.</summary>
    public static async Task DropDatabaseAsync(string connectionString)
    {
        using var phase = TestPhaseTiming.Measure("drop");
        NpgsqlConnection.ClearPool(new NpgsqlConnection(connectionString));
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        var database = builder.Database ?? throw new InvalidOperationException("A pooled pair has no database name.");
        builder.Database = "postgres";
        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Quote(database)} WITH (FORCE)", connection);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    // Cada secuencia vuelve a como la trae la plantilla: sin usar, a su inicio (lo mismo que ALTER SEQUENCE … RESTART); usada
    // por una semilla, a su ultimo valor, para no chocar con las filas sembradas.
    private static async Task<string> RestoreSequencesSqlAsync(NpgsqlConnection connection)
    {
        var sql = new StringBuilder();
        await using var command = new NpgsqlCommand(
            "SELECT schemaname, sequencename, start_value, last_value FROM pg_sequences ORDER BY 1, 2", connection);
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        while (await reader.ReadAsync(CancellationToken.None))
        {
            var name = $"{Quote(reader.GetString(0))}.{Quote(reader.GetString(1))}".Replace("'", "''", StringComparison.Ordinal);
            var restore = reader.IsDBNull(3)
                ? $"SELECT setval('{name}', {reader.GetInt64(2).ToString(CultureInfo.InvariantCulture)}, false);"
                : $"SELECT setval('{name}', {reader.GetInt64(3).ToString(CultureInfo.InvariantCulture)}, true);";
            sql.AppendLine(restore);
        }

        return sql.ToString();
    }

    private static string Key(string schema, string name) => $"{schema}.{name}";

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
