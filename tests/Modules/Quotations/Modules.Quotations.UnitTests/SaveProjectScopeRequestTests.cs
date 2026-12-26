using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Modules.Quotations.Application;

namespace Modules.Quotations.UnitTests;

public sealed class SaveProjectScopeRequestTests
{
    // El resolver es explícito: JsonSchemaExporter se niega a trabajar sin uno, y el serializador sólo lo llena en el primer uso.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    // Lo que el JsonElement existe para distinguir (tarjeta 798): ausente conserva la duración, null la borra.
    [Theory]
    [InlineData("""{"phases":[{"name":"Fase"}]}""", JsonValueKind.Undefined)]
    [InlineData("""{"phases":[{"name":"Fase","durationBusinessDays":null}]}""", JsonValueKind.Null)]
    [InlineData("""{"phases":[{"name":"Fase","durationBusinessDays":10}]}""", JsonValueKind.Number)]
    public void AbsentNullAndNumberStayDistinct(string body, JsonValueKind expected)
    {
        var request = JsonSerializer.Deserialize<SaveProjectScopeRequest>(body, Web);

        Assert.NotNull(request);
        Assert.Equal(expected, Assert.Single(request.Phases!)!.DurationBusinessDays.ValueKind);
    }

    // /openapi/v1.json arma el esquema de cada cuerpo con JsonSchemaExporter: un JsonElement por defecto en el constructor del
    // record lo hacía responder 500.
    [Fact]
    public void ItsJsonSchemaCanBeExported()
    {
        var schema = Web.GetJsonSchemaAsNode(typeof(ProjectPlanPhaseRequest));

        Assert.NotNull(schema["properties"]?["durationBusinessDays"]);
    }

    [Fact]
    public void ABodyWithoutTheDurationIsNotWrittenWithOne()
    {
        var phase = JsonSerializer.Deserialize<ProjectPlanPhaseRequest>("""{"name":"Fase"}""", Web)!;

        var written = JsonSerializer.Serialize(phase, Web);

        // Si se escribiera como null, pasaría de «conserva» a «borra».
        Assert.False(JsonNode.Parse(written)!.AsObject().ContainsKey("durationBusinessDays"));
    }
}
