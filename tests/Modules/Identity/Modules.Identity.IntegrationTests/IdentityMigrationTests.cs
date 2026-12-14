using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static Modules.Identity.IntegrationTests.PasswordAuthApiHarness;

namespace Modules.Identity.IntegrationTests;

/// <summary>
/// Migraciones de Identity que llevan datos. Migra sólo Identity con <see cref="IMigrator"/>,
/// mismo patrón que <c>TenantModulesMigrationTests</c>.
/// </summary>
public sealed class IdentityMigrationTests
{
    private const string PreviousMigration = "20261015083738_AddMessageSoundPreference";
    private const string BeforeCompanyColorScheme = "20261203004354_AddUserTablePreferences";
    private static readonly DateTimeOffset PreferenceUpdatedAt = new(2026, 9, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task EmailVerifiedAtIsBackfilledFromTheFirstProviderLink()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewIdentityContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration, TestContext.Current.CancellationToken);

        var userA = Guid.CreateVersion7();
        var userB = Guid.CreateVersion7();
        var t1 = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddDays(30);
        await ExecuteAsync(connectionString, $"""
            INSERT INTO identity.users (id, email, status, created_at, updated_at) VALUES
                ('{userA}', 'a@example.com', 'Active', now(), now()),
                ('{userB}', 'b@example.com', 'Invited', now(), now());
            INSERT INTO identity.provider_links (id, user_id, provider, subject, linked_at) VALUES
                (gen_random_uuid(), '{userA}', 'google', 'sub-a1', '{t2:O}'),
                (gen_random_uuid(), '{userA}', 'microsoft', 'sub-a2', '{t1:O}');
            """);

        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(t1, await EmailVerifiedAtAsync(connectionString, userA));
        Assert.Null(await EmailVerifiedAtAsync(connectionString, userB));
    }

    // Decisión del owner P9 (2026-12-12): `botanical` se guardaba sin que nadie lo eligiera, así que pasa a `company`. Los
    // demás esquemas, y las demás columnas de la fila, no se tocan.
    [Fact]
    public async Task BotanicalColorSchemesBecomeCompanyAndTheOthersAreKept()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewIdentityContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeCompanyColorScheme, TestContext.Current.CancellationToken);

        var userId = await SeedUserRowAsync(connectionString);
        var muted = await SeedPreferenceAsync(connectionString, userId, "botanical", "Dark", messageSound: false, language: "es-ES");
        var plain = await SeedPreferenceAsync(connectionString, userId, "botanical", "Light");
        var indigo = await SeedPreferenceAsync(connectionString, userId, "indigo", "Dark");
        var ocean = await SeedPreferenceAsync(connectionString, userId, "ocean", "Light");
        var graphite = await SeedPreferenceAsync(connectionString, userId, "graphite", "Light");

        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(
            new PreferenceRow("company", "Dark", false, "es-ES", PreferenceUpdatedAt),
            await PreferenceAsync(connectionString, muted));
        Assert.Equal(new PreferenceRow("company", "Light", true, null, PreferenceUpdatedAt), await PreferenceAsync(connectionString, plain));
        Assert.Equal(new PreferenceRow("indigo", "Dark", true, null, PreferenceUpdatedAt), await PreferenceAsync(connectionString, indigo));
        Assert.Equal(new PreferenceRow("ocean", "Light", true, null, PreferenceUpdatedAt), await PreferenceAsync(connectionString, ocean));
        Assert.Equal(new PreferenceRow("graphite", "Light", true, null, PreferenceUpdatedAt), await PreferenceAsync(connectionString, graphite));
    }

    // La versión anterior no conoce `company` y su valor por defecto es `botanical`: un rollback devuelve los datos ahí.
    [Fact]
    public async Task RollingBackReturnsCompanyToBotanical()
    {
        await using var database = await StartEmptyDatabaseAsync();
        var connectionString = database.GetConnectionString();
        await using var context = NewIdentityContext(connectionString);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        var userId = await SeedUserRowAsync(connectionString);
        var company = await SeedPreferenceAsync(connectionString, userId, "company", "Dark");
        var ocean = await SeedPreferenceAsync(connectionString, userId, "ocean", "Light");

        await migrator.MigrateAsync(BeforeCompanyColorScheme, TestContext.Current.CancellationToken);

        Assert.Equal(new PreferenceRow("botanical", "Dark", true, null, PreferenceUpdatedAt), await PreferenceAsync(connectionString, company));
        Assert.Equal(new PreferenceRow("ocean", "Light", true, null, PreferenceUpdatedAt), await PreferenceAsync(connectionString, ocean));

        await migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private sealed record PreferenceRow(
        string ColorScheme, string Mode, bool MessageSound, string? Language, DateTimeOffset UpdatedAt);

    private static async Task<Guid> SeedUserRowAsync(string connectionString)
    {
        var userId = Guid.CreateVersion7();
        await ExecuteAsync(connectionString, $"""
            INSERT INTO identity.users (id, email, status, created_at, updated_at) VALUES
                ('{userId}', 'preferences@example.com', 'Active', now(), now());
            """);
        return userId;
    }

    /// <summary>Una fila por tenant: la clave es (usuario, tenant). Devuelve el tenant, que identifica la fila.</summary>
    private static async Task<Guid> SeedPreferenceAsync(
        string connectionString,
        Guid userId,
        string colorScheme,
        string mode,
        bool messageSound = true,
        string? language = null)
    {
        var tenantId = Guid.CreateVersion7();
        var languageValue = language is null ? "NULL" : $"'{language}'";
        await ExecuteAsync(connectionString, $"""
            INSERT INTO identity.user_preferences (user_id, tenant_id, color_scheme, mode, message_sound, language, updated_at)
            VALUES ('{userId}', '{tenantId}', '{colorScheme}', '{mode}', {messageSound}, {languageValue}, '{PreferenceUpdatedAt:O}');
            """);
        return tenantId;
    }

    private static async Task<PreferenceRow> PreferenceAsync(string connectionString, Guid tenantId)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(
            "SELECT color_scheme, mode, message_sound, language, updated_at FROM identity.user_preferences WHERE tenant_id = @tenantId",
            connection);
        command.Parameters.AddWithValue("tenantId", tenantId);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        Assert.True(await reader.ReadAsync(TestContext.Current.CancellationToken));
        return new PreferenceRow(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetBoolean(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetFieldValue<DateTimeOffset>(4));
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
