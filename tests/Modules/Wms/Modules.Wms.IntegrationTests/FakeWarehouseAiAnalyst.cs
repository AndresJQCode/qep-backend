using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Modules.Wms.Application;

namespace Modules.Wms.IntegrationTests;

/// <summary>
/// El doble de la IA: captura cada petición tal como la manda el WMS y contesta lo que la prueba le pida; sin indicar nada, una
/// respuesta válida según el propósito. Nunca habla con un proveedor.
/// </summary>
internal sealed class FakeWarehouseAiAnalyst : IWarehouseAiAnalyst
{
    public const string Recommended =
        """
        {"objective":"LessTravel","scope":"All","maxMoves":7,"rules":{"comfortLevelsOnly":true,"sameAisleOnly":false},"explanation":["Acerca lo que más rota.","Deja libres los niveles altos."],"evidence":["f1","f99"]}
        """;

    public const string Explained = """{"paragraphs":["Mueve primero lo de clase A."]}""";

    public const string Answered =
        """
        {"answer":["El pasillo AI-2 concentra el recorrido."],"evidence":["f1"],"suggestedAction":{"objective":"Ergonomics","scope":"ClassA","maxMoves":3,"rules":{"comfortLevelsOnly":false,"sameAisleOnly":true}}}
        """;

    public ConcurrentQueue<WarehouseAiAsk> Asks { get; } = new();

    public WarehouseAiAvailability Availability { get; set; } = new(true, null);

    /// <summary>Si no es <c>null</c>, lo que se contesta a toda petición.</summary>
    public WarehouseAiResult? Result { get; set; }

    public void Register(IServiceCollection services) => services.AddScoped<IWarehouseAiAnalyst>(_ => this);

    public static WarehouseAiResult Ok(string json) =>
        new(WarehouseAiOutcome.Ok, json, null, null, "anthropic", "claude-curated", 120, 45);

    public Task<WarehouseAiAvailability> DescribeAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(Availability);

    public Task<WarehouseAiResult> AnalyzeAsync(WarehouseAiAsk ask, CancellationToken cancellationToken)
    {
        Asks.Enqueue(ask);
        return Task.FromResult(Result ?? Ok(ask.Purpose switch
        {
            "wms.relocation.recommendation" => Recommended,
            "wms.relocation.explanation" => Explained,
            _ => Answered,
        }));
    }
}
