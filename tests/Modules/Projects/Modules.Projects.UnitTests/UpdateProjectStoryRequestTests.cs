using System.Text.Json;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using Modules.Projects.Application;

namespace Modules.Projects.UnitTests;

public sealed class UpdateProjectStoryRequestTests
{
    // El resolver es explícito: JsonSchemaExporter se niega a trabajar sin uno, y el serializador sólo lo llena en el primer uso.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };

    // /openapi/v1.json arma el esquema de cada cuerpo con JsonSchemaExporter: un JsonElement por defecto en el constructor del
    // record lo haría responder 500.
    [Fact]
    public void ItsJsonSchemaCanBeExported()
    {
        var schema = Web.GetJsonSchemaAsNode(typeof(UpdateProjectStoryRequest));

        Assert.NotNull(schema["properties"]?["startDate"]);
    }

    // Lo que el JsonElement existe para distinguir (tarjeta 782): ausente conserva el inicio, null lo borra.
    [Theory]
    [InlineData("""{"title":"Talleres"}""", JsonValueKind.Undefined)]
    [InlineData("""{"title":"Talleres","startDate":null}""", JsonValueKind.Null)]
    [InlineData("""{"title":"Talleres","startDate":"2027-03-01"}""", JsonValueKind.String)]
    public void AbsentNullAndTextStayDistinct(string body, JsonValueKind expected)
    {
        var request = JsonSerializer.Deserialize<UpdateProjectStoryRequest>(body, Web);

        Assert.NotNull(request);
        Assert.Equal(expected, request.StartDate.ValueKind);
    }
}
