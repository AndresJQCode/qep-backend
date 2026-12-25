using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Application;
using Npgsql;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>
/// El orden de <c>GET …/schedule</c> (tarjeta 811): las épicas van por posición y las historias por número, sin importar en qué orden las
/// entregue la base. El dominio siempre agrega al final, así que sólo se puede desordenar con las filas ya guardadas.
/// </summary>
public sealed class ProjectScheduleOrderApiTests
{
    [Fact]
    public async Task EpicsGoByPositionAndStoriesByNumberWhateverTheDatabaseReturns()
    {
        await using var database = await StartDatabaseAsync();
        // Sin índices, project_epics se lee en el orden de la tabla: el índice único (project_id, position) las daría ya ordenadas.
        var connectionString = new NpgsqlConnectionStringBuilder(database.GetConnectionString())
        {
            Options = "-c enable_indexscan=off -c enable_bitmapscan=off",
        }.ConnectionString;
        using var factory = new QepApiFactory(connectionString);
        await SeedTenantAsync(factory);
        using var opened = await OpenedBoard.OpenAsync(factory);
        using var lina = CreateManagerMemberClient(factory, opened.Setup.Members.Lead);
        using var added = await SendAsync(
            lina, HttpMethod.Post, opened.EpicsUrl, new { name = "Soporte posterior" }, ifMatch: "\"1\"");
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        await DisorderAsync(factory, opened.ProjectId);
        await AssertTheRepositoryReturnsThemDisorderedAsync(factory, opened.ProjectId);
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, $"{opened.BoardUrl}/schedule");

        var schedule = await OpenedBoard.JsonOfAsync(response);
        Assert.Equal(
            ["Soporte posterior", "App móvil", "Descubrimiento"],
            schedule.GetProperty("epics").EnumerateArray().Select(epic => epic.GetProperty("name").GetString()));
        Assert.Equal(
            ["HU-1", "HU-2", "HU-3", "HU-4"],
            schedule.GetProperty("stories").EnumerateArray().Select(story => story.GetProperty("key").GetString()));
    }

    // Las épicas quedan en la tabla como 2, 1, 3 (cada UPDATE reescribe la fila al final) y las historias numeradas al revés de su id,
    // que es el orden en que EF las trae. El paso por 100 esquiva los índices únicos.
    private static async Task DisorderAsync(QepApiFactory factory, Guid projectId)
    {
        foreach (var (from, to) in new[] { (1, 100), (3, 1), (100, 3) })
        {
            Assert.Equal(1, await ExecuteSqlAsync(
                factory,
                $"UPDATE projects.project_epics SET position = {to} WHERE project_id = '{projectId}' AND position = {from}"));
        }

        Assert.Equal(4, await ExecuteSqlAsync(
            factory, $"UPDATE projects.project_stories SET number = number + 100 WHERE project_id = '{projectId}'"));
        Assert.Equal(4, await ExecuteSqlAsync(
            factory,
            $"""
            UPDATE projects.project_stories AS story SET number = renumbered.number
            FROM (
                SELECT id, row_number() OVER (ORDER BY id DESC) AS number
                FROM projects.project_stories WHERE project_id = '{projectId}') AS renumbered
            WHERE story.id = renumbered.id
            """));
    }

    // Sin esto la prueba seguiría en verde, sin proteger nada, el día que EF, el repositorio o el plan de Postgres ordenen antes.
    private static async Task AssertTheRepositoryReturnsThemDisorderedAsync(QepApiFactory factory, Guid projectId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>()
            .FindAsync(Guid.Parse(TenantId), projectId, TestContext.Current.CancellationToken);
        Assert.NotNull(project);
        Assert.Equal([4, 3, 2, 1], project.Stories.Select(story => story.Number));
        var positions = project.Epics.Select(epic => epic.Position).ToList();
        Assert.False(
            positions.SequenceEqual([1, 2, 3]),
            "El repositorio ya entrega las épicas por posición: la prueba no puede detectar que falte el orden.");
    }
}
