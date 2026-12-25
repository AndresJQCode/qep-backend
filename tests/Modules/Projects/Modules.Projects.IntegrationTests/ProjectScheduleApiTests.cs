using System.Net;
using System.Text.Json;
using Modules.Quotations.Domain;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary><c>GET …/projects/{id}/schedule</c> por HTTP (tarjeta 782): fechas, días no laborables e hitos por fecha, sin dinero.</summary>
public sealed class ProjectScheduleApiTests
{
    // Una tarifa por hora que nada más trae: si la lectura la copiara de la cotización, esta prueba la vería.
    private const decimal TrapRate = 8765432m;

    private static string ScheduleUrl(Guid projectId) => $"{ProjectsUrl()}/{projectId}/schedule";

    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string[] NamesOf(JsonElement element) => [.. element.EnumerateObject().Select(property => property.Name)];

    private static void AssertNoAmount(JsonElement element, decimal[] amounts)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    AssertNoAmount(property.Value, amounts);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    AssertNoAmount(item, amounts);
                }

                break;
            case JsonValueKind.Number:
                Assert.True(!amounts.Contains(element.GetDecimal()), $"La respuesta trae el monto {element.GetRawText()}.");
                break;
        }
    }

    [Fact]
    public async Task TheScheduleShowsDatesNonWorkingDaysAndMilestonesWithoutMoney()
    {
        var clock = new MutableTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var (database, factory) = await OpenAsync(configureServices: clock.Replace());
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedWithBillingAsync(
            factory,
            ProjectBillingMode.Fixed,
            rates: [new ProjectRoleRate(DevelopmentRole, "Desarrollo", TrapRate)]);
        var projectId = await ProjectBillingApiTests.CreateProjectAsync(factory, setup);
        using var worker = CreateWorkerClient(factory, setup.Members.Worker);
        using var opened = await SendAsync(worker, HttpMethod.Get, $"{ProjectsUrl()}/{projectId}");
        var stories = (await JsonOfAsync(opened)).GetProperty("stories");

        async Task SetDatesAsync(string key, string startDate, string? dueDate, string ifMatch)
        {
            var story = stories.EnumerateArray().Single(candidate => candidate.GetProperty("key").GetString() == key);
            using var saved = await SendAsync(
                worker,
                HttpMethod.Put,
                $"{ProjectsUrl()}/{projectId}/stories/{story.GetProperty("id").GetGuid()}",
                new
                {
                    title = story.GetProperty("title").GetString(),
                    epicId = story.GetProperty("epicId").GetString(),
                    startDate,
                    dueDate,
                    criteria = Array.Empty<object>(),
                },
                ifMatch: ifMatch);
            await JsonOfAsync(saved);
        }

        await SetDatesAsync("HU-1", "2026-12-14", "2026-12-18", "\"1\"");
        await SetDatesAsync("HU-4", "2027-01-12", null, "\"2\"");
        using var reader = CreateReader(factory);

        using var response = await SendAsync(
            reader, HttpMethod.Get, ScheduleUrl(projectId), evidenceFile: "projects_schedule.json");
        var schedule = await JsonOfAsync(response);

        Assert.Equal("2026-12-20", schedule.GetProperty("today").GetString());
        Assert.Equal("2026-12-14", schedule.GetProperty("startsOn").GetString());
        Assert.Equal("2027-03-31", schedule.GetProperty("endsOn").GetString());
        var milestone = Assert.Single(schedule.GetProperty("milestones").EnumerateArray());
        Assert.Equal("Cierre", milestone.GetProperty("name").GetString());
        Assert.Equal("2027-03-31", milestone.GetProperty("date").GetString());

        var nonWorkingDays = schedule.GetProperty("nonWorkingDays").EnumerateArray().Select(day => day.GetString()).ToList();
        Assert.Equal("2026-10-17", nonWorkingDays[0]);
        Assert.Equal("2027-05-30", nonWorkingDays[^1]);
        Assert.Contains("2026-12-25", nonWorkingDays);
        Assert.Contains("2027-01-01", nonWorkingDays);
        Assert.DoesNotContain("2026-12-24", nonWorkingDays);

        var fourth = schedule.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("key").GetString() == "HU-4");
        Assert.Equal("2027-01-12", fourth.GetProperty("startDate").GetString());
        Assert.Equal(JsonValueKind.Null, fourth.GetProperty("dueDate").ValueKind);
        Assert.Empty(schedule.GetProperty("allowedActions").EnumerateArray());

        Assert.Equal(
            ["version", "today", "startsOn", "endsOn", "nonWorkingDays", "epics", "stories", "milestones", "allowedActions"],
            NamesOf(schedule));
        Assert.Equal(["id", "name", "startsOn", "endsOn", "storiesDone", "storiesTotal"], NamesOf(schedule.GetProperty("epics")[0]));
        Assert.Equal(
            ["id", "key", "title", "epicId", "column", "assigneeName", "startDate", "dueDate", "estimatedMinutes", "overdue"],
            NamesOf(fourth));
        Assert.Equal(["id", "name", "date"], NamesOf(milestone));
        AssertNoAmount(
            schedule,
            [
                4000000m, 3000000m, 1000000m, 570000m, 4570000m, 5000000m, 950000m, 5950000m, 2000000m, 380000m, 2380000m, 500000m,
                95000m, 595000m, 12500000m, TrapMilestoneAmount, TrapRate,
            ]);
    }

    [Fact]
    public async Task AnUnknownProjectIs404()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var reader = CreateReader(factory);

        using var response = await SendAsync(reader, HttpMethod.Get, ScheduleUrl(Guid.CreateVersion7()));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var (code, _) = await ProblemOfAsync(response);
        Assert.Equal("projects.project.not_found", code);
    }
}
