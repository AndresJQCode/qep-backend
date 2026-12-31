using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Modules.Pos.Application.Restaurant;

namespace Modules.Pos.IntegrationTests;

/// <summary>
/// El doble de la IA: captura cada petición tal como la manda Pos y contesta lo que la prueba le pida; sin indicar nada, un borrador
/// vacío. Nunca habla con un proveedor.
/// </summary>
internal sealed class FakeRestaurantAiAnalyst : IRestaurantAiAnalyst
{
    public ConcurrentQueue<RestaurantAiAsk> Asks { get; } = new();

    public RestaurantAiAvailability Availability { get; set; } = new(true, null);

    /// <summary>La respuesta a cada petición; recibe la petición para armarla con sus refs.</summary>
    public Func<RestaurantAiAsk, RestaurantAiResult> Respond { get; set; } =
        _ => Ok("""{"items":[],"questions":[],"unmatched":[]}""");

    public void Register(IServiceCollection services) => services.AddScoped<IRestaurantAiAnalyst>(_ => this);

    public static RestaurantAiResult Ok(string json) =>
        new(RestaurantAiOutcome.Ok, json, null, null, "anthropic", "claude-curated", 120, 45);

    public static RestaurantAiResult Failure(RestaurantAiOutcome outcome, TimeSpan? retryAfter = null) =>
        new(outcome, null, null, retryAfter, "anthropic", "claude-curated", 120, 0);

    /// <summary>La ref de cada producto del menú que recibió, por su nombre.</summary>
    public static IReadOnlyDictionary<string, string> RefsOf(RestaurantAiAsk ask)
    {
        using var menu = JsonDocument.Parse(ask.InputJson);
        return menu.RootElement.GetProperty("menu").EnumerateArray()
            .SelectMany(category => category.GetProperty("products").EnumerateObject())
            .ToDictionary(product => product.Value.GetString()!, product => product.Name, StringComparer.Ordinal);
    }

    public Task<RestaurantAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Availability);

    public Task<RestaurantAiResult> AnalyzeAsync(RestaurantAiAsk ask, CancellationToken cancellationToken)
    {
        Asks.Enqueue(ask);
        return Task.FromResult(Respond(ask));
    }
}
