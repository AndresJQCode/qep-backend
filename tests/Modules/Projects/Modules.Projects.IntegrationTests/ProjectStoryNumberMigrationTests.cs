using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Infrastructure.Persistence;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;

namespace Modules.Projects.IntegrationTests;

/// <summary>AddStoryNumberCounter (spec 2026-12-19, rebanada 3): el contador <c>last_story_number</c> arranca en el número más alto que
/// ya tiene cada proyecto y no toca ninguna fila de historias. Lo guardado es lo que se prueba.</summary>
public sealed class ProjectStoryNumberMigrationTests
{
    private const string LastMigrationBeforeTheCounter = "20261219104259_AddStoryDetail";

    [Fact]
    public async Task TheMigrationFillsTheCounterWithTheHighestNumber()
    {
        await using var database = await StartDatabaseAsync();
        using var factory = new QepApiFactory(database.GetConnectionString());
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ProjectsDbContext>();
        var migrator = context.GetService<IMigrator>();

        await migrator.MigrateAsync(LastMigrationBeforeTheCounter, TestContext.Current.CancellationToken);

        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        var withStories = Guid.NewGuid();
        var withoutStories = Guid.NewGuid();
        await using (var insert = new NpgsqlCommand(
            "INSERT INTO projects.projects (id, tenant_id, name, status, customer_id, customer_name, responsible_member_id, version, created_at, updated_at) VALUES " +
            "(@withStories, @tenant, 'Proyecto con historias', 'Active', @customer, 'Verde Esencial S.A.S.', @responsible, 1, now(), now()), " +
            "(@withoutStories, @tenant, 'Proyecto sin historias', 'Active', @customer, 'Verde Esencial S.A.S.', @responsible, 1, now(), now()); " +
            "INSERT INTO projects.project_stories (id, tenant_id, project_id, number, title, \"column\", out_of_scope, created_at, updated_at) VALUES " +
            "(gen_random_uuid(), @tenant, @withStories, 1, 'Primera', 'ToDo', false, now(), now()), " +
            "(gen_random_uuid(), @tenant, @withStories, 2, 'Segunda', 'ToDo', false, now(), now()), " +
            "(gen_random_uuid(), @tenant, @withStories, 4, 'Cuarta', 'Done', true, now(), now())",
            connection))
        {
            insert.Parameters.AddWithValue("withStories", withStories);
            insert.Parameters.AddWithValue("withoutStories", withoutStories);
            insert.Parameters.AddWithValue("tenant", Guid.Parse(TenantId));
            insert.Parameters.AddWithValue("customer", Guid.NewGuid());
            insert.Parameters.AddWithValue("responsible", Guid.NewGuid());
            await insert.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        await migrator.MigrateAsync(null, TestContext.Current.CancellationToken);

        var counters = new Dictionary<Guid, int>();
        await using (var select = new NpgsqlCommand(
            "SELECT id, last_story_number FROM projects.projects WHERE id IN (@withStories, @withoutStories)", connection))
        {
            select.Parameters.AddWithValue("withStories", withStories);
            select.Parameters.AddWithValue("withoutStories", withoutStories);
            await using var reader = await select.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                counters[reader.GetGuid(0)] = reader.GetInt32(1);
            }
        }

        Assert.Equal(4, counters[withStories]);
        Assert.Equal(0, counters[withoutStories]);

        var stories = new List<(int Number, string Title, string Column, bool OutOfScope)>();
        await using (var select = new NpgsqlCommand(
            "SELECT number, title, \"column\", out_of_scope FROM projects.project_stories WHERE project_id = @id ORDER BY number", connection))
        {
            select.Parameters.AddWithValue("id", withStories);
            await using var reader = await select.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                stories.Add((reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3)));
            }
        }

        Assert.Equal(
            [(1, "Primera", "ToDo", false), (2, "Segunda", "ToDo", false), (4, "Cuarta", "Done", true)],
            stories);
    }
}
