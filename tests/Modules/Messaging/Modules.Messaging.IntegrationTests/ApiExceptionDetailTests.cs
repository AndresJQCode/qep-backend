using System.Security.Claims;
using Api;
using BuildingBlocks.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Messaging.Domain;
using Modules.Platform.Application;
using Modules.Platform.Domain;

namespace Modules.Messaging.IntegrationTests;

/// <summary>
/// El <c>detail</c> de la respuesta según el status que mapeó la excepción (spec 2026-12-11, <c>detail</c> genérico en los 500): una
/// excepción ajena (Npgsql, S3, red) no entrega su <c>Message</c> al cliente; las nuestras (4xx, 422, 502, 503) sí. Vive acá por la misma
/// razón que <see cref="ApiExceptionLoggingTests"/>: es el único proyecto de pruebas con acceso a los internos de <c>Api</c>; no levanta
/// contenedores.
/// </summary>
public sealed class ApiExceptionDetailTests
{
    private const string UnexpectedDetail = "Ocurrió un error inesperado en el servidor. Intenta de nuevo en unos minutos.";

    private const string NpgsqlLikeMessage =
        "23505: duplicate key value violates unique constraint \"ix_sentinel_secret\" on table \"platform.sentinel\"";

    [Fact]
    public async Task AnUnexpectedExceptionAnswersAFixedDetail()
    {
        var problem = await HandleAsync(new InvalidOperationException(NpgsqlLikeMessage));

        Assert.Equal(StatusCodes.Status500InternalServerError, problem.Status);
        Assert.Equal(UnexpectedDetail, problem.Detail);
        Assert.DoesNotContain("ix_sentinel_secret", problem.Detail, StringComparison.Ordinal);
        Assert.Equal("server.unexpected", problem.Extensions["code"]);
        Assert.True(problem.Extensions.ContainsKey("traceId"));
    }

    [Fact]
    public async Task ADomainErrorKeepsItsMessage()
    {
        var problem = await HandleAsync(new MessagingDomainException("messaging.sample.rule", "Mensaje de dominio."));

        Assert.Equal(StatusCodes.Status422UnprocessableEntity, problem.Status);
        Assert.Equal("Mensaje de dominio.", problem.Detail);
    }

    [Fact]
    public async Task AnUpstreamFailureKeepsItsMessage()
    {
        var problem = await HandleAsync(new UpstreamServiceException("siigo.unexpected_response", "Siigo answered HTTP 500."));

        Assert.Equal(StatusCodes.Status502BadGateway, problem.Status);
        Assert.Equal("Siigo answered HTTP 500.", problem.Detail);
    }

    [Fact]
    public async Task AServiceUnavailableKeepsItsMessage()
    {
        var problem = await HandleAsync(new ServiceUnavailableException("store.captcha.unavailable", "Turnstile timed out."));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.Status);
        Assert.Equal("Turnstile timed out.", problem.Detail);
    }

    [Fact]
    public async Task AClientErrorKeepsItsMessage()
    {
        var problem = await HandleAsync(new ResourceConflictException("catalog.product.code_taken", "Taken."));

        Assert.Equal(StatusCodes.Status409Conflict, problem.Status);
        Assert.Equal("Taken.", problem.Detail);
    }

    // El binder y Kestrel lanzan con su propio 4xx: se conserva cada uno, no sólo el 400, y su texto en inglés no sale.
    [Theory]
    [InlineData(StatusCodes.Status400BadRequest)]
    [InlineData(StatusCodes.Status413PayloadTooLarge)]
    public async Task AnUnreadableRequestKeepsItsStatusAndAnswersAFixedDetail(int statusCode)
    {
        var problem = await HandleAsync(new BadHttpRequestException("Failed to bind parameter \"Guid id\" from \"abc\".", statusCode));

        Assert.Equal(statusCode, problem.Status);
        Assert.Equal("La solicitud no se pudo leer. Revisa los datos e intenta de nuevo.", problem.Detail);
        Assert.Equal("request.failed", problem.Extensions["code"]);
    }

    // Criterio 3: cambiar lo que viaja al cliente no pierde el diagnóstico. La fila de `platform.request_failures` guarda el Message
    // y el ToString(); el log guarda la excepción entera.
    [Fact]
    public async Task TheFailureRowAndTheLogKeepTheFullMessage()
    {
        var exception = new InvalidOperationException(NpgsqlLikeMessage);
        var logger = new CapturingHandlerLogger();
        var failureLog = new CountingFailureLog();
        var handler = new ApiExceptionHandler(new CapturingProblemDetailsService(), logger);
        var services = new ServiceCollection()
            .AddSingleton<IRequestFailureLog>(failureLog)
            .AddSingleton<IClock>(new FixedClock())
            .BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/tenants/x/api-keys";
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "caller")], "Test"));

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        var failure = Assert.Single(failureLog.Received);
        Assert.Equal(StatusCodes.Status500InternalServerError, failure.StatusCode);
        Assert.Contains("ix_sentinel_secret", failure.Message, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", failure.Detail, StringComparison.Ordinal);
        Assert.Contains("ix_sentinel_secret", failure.Detail, StringComparison.Ordinal);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(exception, entry.Exception);
        Assert.Equal(5000, entry.EventId.Id);
    }

    private static async Task<ProblemDetails> HandleAsync(Exception exception)
    {
        var problems = new CapturingProblemDetailsService();
        var handler = new ApiExceptionHandler(problems, new CapturingHandlerLogger());
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Get;
        context.Request.Path = "/api/v1/tenants/x/things";

        await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return Assert.IsType<ProblemDetails>(problems.Written);
    }
}
