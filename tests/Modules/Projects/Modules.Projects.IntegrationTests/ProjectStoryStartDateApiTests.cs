using System.Net;
using System.Text.Json;
using static Modules.Projects.IntegrationTests.ProjectsApiHarness;
using static Modules.Projects.IntegrationTests.ProjectsQuotationSeed;

namespace Modules.Projects.IntegrationTests;

/// <summary>La fecha de inicio de una historia por HTTP (tarjeta 782): ausente conserva, <c>null</c> borra y un inicio posterior al fin
/// es 422 en <c>startDate</c>.</summary>
public sealed class ProjectStoryStartDateApiTests
{
    private static async Task<JsonElement> JsonOfAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await BodyAsync(response);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static void AssertDates(JsonElement story, string? startDate, string? dueDate)
    {
        Assert.Equal(startDate, story.GetProperty("startDate").GetString());
        Assert.Equal(dueDate, story.GetProperty("dueDate").GetString());
    }

    [Fact]
    public async Task ThePutKeepsClearsAndValidatesTheStartDate()
    {
        var (database, factory) = await OpenAsync();
        await using var _ = database;
        using var __ = factory;
        using var setup = await SetUpApprovedAsync(factory);
        using var manager = CreateManager(factory);
        using var created = await SendAsync(
            manager,
            HttpMethod.Post,
            $"{ProjectsUrl()}/from-quotation",
            new { quotationId = setup.Quotation.Id, name = "Portal de pacientes", responsibleMemberId = setup.Members.Worker.MembershipId });
        var board = await JsonOfAsync(created, HttpStatusCode.Created);
        var first = board.GetProperty("stories").EnumerateArray().Single(story => story.GetProperty("key").GetString() == "HU-1");
        var url = $"{ProjectsUrl()}/{board.GetProperty("id").GetGuid()}/stories/{first.GetProperty("id").GetGuid()}";
        var epicId = first.GetProperty("epicId").GetGuid();
        using var worker = CreateWorkerClient(factory, setup.Members.Worker);

        Dictionary<string, object?> Body(string dueDate) => new()
        {
            ["title"] = "Talleres con el cliente",
            ["epicId"] = epicId,
            ["dueDate"] = dueDate,
            ["criteria"] = Array.Empty<object>(),
        };

        async Task<HttpResponseMessage> PutAsync(Dictionary<string, object?> body, string ifMatch) =>
            await SendAsync(worker, HttpMethod.Put, url, body, ifMatch: ifMatch);

        async Task<JsonElement> ReadAsync()
        {
            using var response = await SendAsync(worker, HttpMethod.Get, url);
            return await JsonOfAsync(response);
        }

        var both = Body("2027-03-15");
        both["startDate"] = "2027-03-01";
        using var saved = await PutAsync(both, "\"1\"");
        await JsonOfAsync(saved);
        AssertDates(await ReadAsync(), "2027-03-01", "2027-03-15");

        // El frontend anterior no manda la clave: su guardado no borra el inicio ni es un cambio.
        using var untouched = await PutAsync(Body("2027-03-15"), "\"2\"");
        AssertDates(await JsonOfAsync(untouched), "2027-03-01", "2027-03-15");
        Assert.Equal("\"2\"", untouched.Headers.ETag?.Tag);

        using var inverted = await PutAsync(Body("2027-02-28"), "\"2\"");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inverted.StatusCode);
        var (code, errors) = await ProblemOfAsync(inverted);
        Assert.Equal("validation.failed", code);
        Assert.Equal(["startDate"], errors.Keys);
        AssertDates(await ReadAsync(), "2027-03-01", "2027-03-15");

        var clear = Body("2027-03-15");
        clear["startDate"] = null;
        using var cleared = await PutAsync(clear, "\"2\"");
        await JsonOfAsync(cleared);
        AssertDates(await ReadAsync(), null, "2027-03-15");
    }
}
