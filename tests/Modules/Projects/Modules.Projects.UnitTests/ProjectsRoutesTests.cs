using BuildingBlocks.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Api;

namespace Modules.Projects.UnitTests;

/// <summary>Todas las escrituras de Proyectos guardan por <c>ProjectsUnitOfWork</c>, que traduce la carrera de escritura a 412
/// <c>concurrency.conflict</c> (tarjeta 692, resto de la 682). Si una ruta nueva no declara ese 412, OpenAPI le promete al cliente una respuesta que
/// no existe. Armar los endpoints no necesita base ni host.</summary>
public sealed class ProjectsRoutesTests
{
    private const string Base = "/api/v1/tenants/{tenantId:guid}/projects";

    [Fact]
    public void EveryWriteRouteDeclaresThe412OfAWriteRace()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var writes = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText!.StartsWith(Base, StringComparison.Ordinal))
            .Select(endpoint => (
                Method: endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single(),
                Route: endpoint.RoutePattern.RawText![Base.Length..],
                Statuses: endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).ToList()))
            .Where(route => route.Method != HttpMethods.Get)
            .ToList();

        Assert.NotEmpty(writes);
        var missing = writes
            .Where(route => !route.Statuses.Contains(StatusCodes.Status412PreconditionFailed))
            .Select(route => $"{route.Method} {route.Route}")
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, "These writes do not declare the 412: " + string.Join(", ", missing));
    }
}
