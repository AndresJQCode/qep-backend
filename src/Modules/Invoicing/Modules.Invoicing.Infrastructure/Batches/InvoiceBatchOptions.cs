namespace Modules.Invoicing.Infrastructure.Batches;

/// <summary>Las tandas de facturación (<c>Invoicing:Batches</c>). Sólo el intervalo del worker cuando no hay timbre: lo demás es contrato del
/// dominio (50 pedidos, 1 intento).</summary>
public sealed class InvoiceBatchOptions
{
    public const string SectionName = "Invoicing:Batches";

    /// <summary>Cada cuántos segundos mira el worker si hay pedidos por facturar, sin timbre. Mínimo 1.</summary>
    public int PollSeconds { get; set; } = 5;
}
