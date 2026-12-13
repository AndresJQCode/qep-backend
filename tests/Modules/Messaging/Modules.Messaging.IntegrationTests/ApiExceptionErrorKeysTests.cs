using Api;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Modules.Messaging.Domain;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// Las claves del mapa <c>errors</c> del 422 salen en camelCase por segmento, venga la falla de FluentValidation o de un error de dominio con
/// <c>IHasFieldErrors</c> (spec 2026-12-11, claves del mapa <c>errors</c> en camelCase). Los valores esperados son literales escritos a mano, no
/// el resultado de la regla. Vive acá por la misma razón que <see cref="ApiExceptionDetailTests"/>: es el único proyecto de pruebas con acceso a
/// los internos de <c>Api</c>; no levanta contenedores.
/// </summary>
public sealed class ApiExceptionErrorKeysTests
{
    [Theory]
    [InlineData("Name", "name")]
    [InlineData("Variants[0].Pricing", "variants[0].pricing")]
    [InlineData("Parties.Billing.PersonType", "parties.billing.personType")]
    [InlineData("Variants[1].OptionValueIds[0]", "variants[1].optionValueIds[0]")]
    [InlineData("[0].Name", "[0].name")]
    [InlineData("Variants[0].Pricing.Prices.COP", "variants[0].pricing.prices.COP")]
    [InlineData("contract.endDate", "contract.endDate")]
    [InlineData("", "")]
    [InlineData("IDNumber", "idNumber")]
    [InlineData("ETag", "eTag")]
    [InlineData("secrets.apiToken", "secrets.apiToken")]
    public async Task AValidationKeyIsCamelCasedPerSegment(string rawKey, string expectedKey)
    {
        var exception = new ValidationException([new ValidationFailure(rawKey, "Mensaje.")]);

        var errors = await ErrorsOfAsync(exception);

        var entry = Assert.Single(errors);
        Assert.Equal(expectedKey, entry.Key);
        Assert.Equal(["Mensaje."], entry.Value);
    }

    [Fact]
    public async Task TwoFailuresThatCollapseShareOneKey()
    {
        var exception = new ValidationException(
        [
            new ValidationFailure("Name", "Primero."),
            new ValidationFailure("name", "Segundo.")
        ]);

        var errors = await ErrorsOfAsync(exception);

        var entry = Assert.Single(errors);
        Assert.Equal("name", entry.Key);
        Assert.Equal(["Primero.", "Segundo."], entry.Value);
    }

    [Fact]
    public async Task FieldErrorsAreCamelCasedToo()
    {
        var exception = new MessagingDomainException(
            "messaging.sample.rule",
            "Mensaje de dominio.",
            fieldErrors: new Dictionary<string, string[]> { ["Variants[1].Code"] = ["Repetido."] });

        var errors = await ErrorsOfAsync(exception);

        var entry = Assert.Single(errors);
        Assert.Equal("variants[1].code", entry.Key);
        Assert.Equal(["Repetido."], entry.Value);
    }

    [Fact]
    public async Task FieldErrorsThatCollapseShareOneKeyKeepingTheMessagesInOrder()
    {
        var exception = new MessagingDomainException(
            "messaging.sample.rule",
            "Mensaje de dominio.",
            fieldErrors: new Dictionary<string, string[]>
            {
                ["Code"] = ["Uno."],
                ["code"] = ["Dos.", "Tres."]
            });

        var errors = await ErrorsOfAsync(exception);

        var entry = Assert.Single(errors);
        Assert.Equal("code", entry.Key);
        Assert.Equal(["Uno.", "Dos.", "Tres."], entry.Value);
    }

    private static async Task<IDictionary<string, string[]>> ErrorsOfAsync(Exception exception)
    {
        var problems = new CapturingProblemDetailsService();
        var handler = new ApiExceptionHandler(problems, new CapturingHandlerLogger());
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/tenants/x/things";

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        var problem = Assert.IsType<ProblemDetails>(problems.Written);
        return Assert.IsAssignableFrom<IDictionary<string, string[]>>(problem.Extensions["errors"]);
    }
}
