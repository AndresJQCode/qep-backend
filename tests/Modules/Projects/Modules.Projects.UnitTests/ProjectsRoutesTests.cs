using BuildingBlocks.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Modules.Projects.Api;

namespace Modules.Projects.UnitTests;

/// <summary>Todas las escrituras de Proyectos guardan por <c>ProjectsUnitOfWork</c>, que traduce la carrera de escritura a 412
/// <c>concurrency.conflict</c> (tarjeta 692, resto de la 682). Si una ruta no declara ese 412, OpenAPI le oculta al cliente una respuesta que
/// sí existe. Armar los endpoints no necesita base ni host.</summary>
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
            // suggest (tarjeta 784) y preview (tarjeta 786) son POST porque llevan cuerpo, pero no escriben nada: declarar un 412 sería anunciar una
            // respuesta que no existe.
            .Where(route => $"{route.Method} {route.Route}" is not (
                "POST /{id:guid}/schedule/suggest" or "POST /{id:guid}/schedule/preview"))
            .ToList();

        Assert.NotEmpty(writes);
        var missing = writes
            .Where(route => !route.Statuses.Contains(StatusCodes.Status412PreconditionFailed))
            .Select(route => $"{route.Method} {route.Route}")
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, "These writes do not declare the 412: " + string.Join(", ", missing));
    }

    [Fact]
    public void TheUpdateRouteDeclaresItsPolicyAndItsAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var route = Assert.Single(
            ((IEndpointRouteBuilder)app).DataSources
                .SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}"
                && endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single() == HttpMethods.Put);

        Assert.Equal(
            ["projects.manage"],
            route.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(data => data.Policy));
        Assert.Equal(
            [200, 403, 404, 409, 412, 422, 428],
            route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
    }

    [Fact]
    public void TheScheduleWriteRouteDeclaresItsPolicyAndItsAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var route = Assert.Single(
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}/schedule"
                && endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single() == HttpMethods.Put);

        Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
        Assert.Equal(
            [200, 403, 404, 409, 412, 422, 428],
            route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
    }

    [Fact]
    public void TheBaselineRouteDeclaresItsPolicyAndItsAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var route = Assert.Single(
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}/schedule/baseline");

        Assert.Equal(HttpMethods.Post, Assert.Single(route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
        Assert.Equal(
            [200, 403, 404, 409, 412, 422, 428],
            route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
    }

    [Fact]
    public void TheDependenciesRouteDeclaresItsPolicyAndItsAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var route = Assert.Single(
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}/stories/{storyId:guid}/dependencies");

        Assert.Equal(HttpMethods.Put, Assert.Single(route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
        Assert.Equal(
            [200, 403, 404, 409, 412, 422, 428],
            route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
    }

    [Fact]
    public void ThePreviewRouteDeclaresItsPolicyAndItsAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var route = Assert.Single(
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}/schedule/preview");

        Assert.Equal(HttpMethods.Post, Assert.Single(route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
        Assert.Equal(
            [200, 403, 404, 422],
            route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
    }

    [Fact]
    public void TheSuggestRouteDeclaresItsPolicyAndItsAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var route = Assert.Single(
            ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>(),
            endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}/schedule/suggest");

        Assert.Equal(HttpMethods.Post, Assert.Single(route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
        Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
        Assert.Equal(
            [200, 403, 404, 422],
            route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
    }

    [Fact]
    public void TheDeliveryRoutesDeclareTheirPolicyAndTheirAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText == Base + "/{id:guid}/epics/{epicId:guid}/delivery")
            .ToList();

        Assert.Equal(
            [HttpMethods.Delete, HttpMethods.Post],
            routes.Select(route => route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()).Order(StringComparer.Ordinal));
        Assert.All(routes, route =>
        {
            Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
            Assert.Equal(
                [200, 403, 404, 409, 412, 422, 428],
                route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
        });
    }

    [Fact]
    public void TheEndingRoutesDeclareTheirPolicyAndTheirAnswers()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>().ToList();

        Assert.All(
            new (string Route, int[] Statuses)[]
            {
                ("/{id:guid}/close", [200, 403, 404, 409, 412, 422, 428]),
                ("/{id:guid}/cancel", [200, 403, 404, 409, 412, 422, 428]),
                ("/{id:guid}/reopen", [200, 403, 404, 409, 412, 428]),
            },
            expected =>
            {
                var route = Assert.Single(endpoints, endpoint => endpoint.RoutePattern.RawText == Base + expected.Route);
                Assert.Equal(HttpMethods.Post, Assert.Single(route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods));
                Assert.Equal("projects.manage", Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
                Assert.Equal(
                    expected.Statuses,
                    route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(metadata => metadata.StatusCode).Order());
            });
    }

    // Tarjeta 804: toda escritura del trabajo de un proyecto puede responder 409 projects.project.finished, y pausar y reanudar,
    // invalid_transition.
    [Fact]
    public void EveryWriteOfTheProjectDeclaresThe409OfAFinishedOne()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddScoped<IRequestDispatcher>(_ => throw new NotSupportedException());
        using var app = builder.Build();
        app.MapProjectsEndpoints();

        var declaring = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>()
                .Any(metadata => metadata.StatusCode == StatusCodes.Status409Conflict))
            .Select(endpoint => $"{endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Single()} {endpoint.RoutePattern.RawText![Base.Length..]}")
            .ToHashSet(StringComparer.Ordinal);

        string[] writes =
        [
            "POST /{id:guid}/stories",
            "PUT /{id:guid}/stories/{storyId:guid}",
            "DELETE /{id:guid}/stories/{storyId:guid}",
            "POST /{id:guid}/stories/{storyId:guid}/move",
            "PUT /{id:guid}/stories/{storyId:guid}/dependencies",
            "POST /{id:guid}/epics",
            "PUT /{id:guid}/epics/{epicId:guid}",
            "PUT /{id:guid}/schedule",
            "POST /{id:guid}/schedule/baseline",
            "PUT /{id:guid}",
            "POST /{id:guid}/pause",
            "POST /{id:guid}/resume",
            "POST /{id:guid}/stories/{storyId:guid}/timer/start",
            "POST /{id:guid}/stories/{storyId:guid}/time-entries",
            "PUT /{id:guid}/stories/{storyId:guid}/time-entries/{entryId:guid}",
            "DELETE /{id:guid}/stories/{storyId:guid}/time-entries/{entryId:guid}",
        ];
        Assert.Equal([], writes.Where(write => !declaring.Contains(write)));
    }
}
