namespace Modules.Siigo.Application.CallFailures;

/// <summary>
/// Los filtros de la lista de llamadas fallidas de Siigo, como la ruta vieja se los entrega a Facturación electrónica: llegan como texto y
/// ya validados. El tenant va aparte, como en los demás métodos de <see cref="ISiigoInvoicing"/>.
/// </summary>
/// <param name="Operation">El nombre canónico de la <see cref="Domain.SiigoCallOperation"/>, o <c>null</c> para todas.</param>
/// <param name="Status">El código HTTP que respondió Siigo.</param>
/// <param name="From">Desde cuándo, en ISO 8601.</param>
/// <param name="To">Hasta cuándo, en ISO 8601.</param>
/// <param name="Page">La página pedida, desde 1.</param>
/// <param name="PageSize">Cuántas filas por página.</param>
public sealed record SiigoCallFailureFilter(
    string? Operation, string? Status, string? From, string? To, string? Page, string? PageSize);
