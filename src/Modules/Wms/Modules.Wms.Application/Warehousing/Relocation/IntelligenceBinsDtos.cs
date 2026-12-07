namespace Modules.Wms.Application;

// Spec 2026-12-07 (inteligencia por ubicación). Contrato backend for frontend: los modos «Color por» del plano pintan cada campo tal
// cual; la pantalla no calcula cortes ABC ni recorridos.

/// <summary>
/// <c>Items</c> trae una fila por cada ubicación candidata del motor, incluidas las vacías, porque la pantalla no conoce la regla de
/// candidata; lo que no viene (muelles, cuarentena, hojas fuera del plano) se pinta como «sin dato». Va en orden ordinal de ruta y
/// después por id.
/// </summary>
public sealed record IntelligenceBinsDto(int WindowDays, IReadOnlyList<IntelligenceBinDto> Items);

/// <summary>
/// <c>AbcClass</c> es la mejor clase (<c>A</c>, <c>B</c> o <c>C</c>) de lo que hay en la ubicación, y <c>null</c> sólo sin contenido
/// reubicable: con contenido y sin picks es <c>C</c>, que es lo que diría la propuesta al moverlo. Las cifras por día van con dos
/// decimales y nunca son <c>null</c>.
/// </summary>
public sealed record IntelligenceBinDto(Guid LocationId, string? AbcClass, decimal PickLinesPerDay, decimal MetersPerDay);
