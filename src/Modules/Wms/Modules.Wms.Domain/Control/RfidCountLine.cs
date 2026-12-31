namespace Modules.Wms.Domain.Control;

/// <summary>Lo que un conteo por RFID dijo de un producto. <see cref="ExpectedQty"/> es lo que el sistema tenía: se guarda para
/// explicar después la diferencia y ningún DTO lo lleva.</summary>
public sealed class RfidCountLine
{
    private readonly List<RfidCountLineTask> _tasks = [];

    private RfidCountLine()
    {
    }

    public Guid Id { get; private set; }

    public Guid VariantId { get; private set; }

    public int TagsRead { get; private set; }

    /// <summary>La cantidad escrita a mano, que reemplaza a lo leído; nula si no se escribió.</summary>
    public decimal? ManualQty { get; private set; }

    public decimal ExpectedQty { get; private set; }

    public RfidCountStatus Status { get; private set; }

    /// <summary>El ajuste propuesto o reutilizado, sin FK; nulo si no se propuso ninguno.</summary>
    public Guid? AdjustmentId { get; private set; }

    /// <summary>Las tareas <c>Count</c> que el producto dejó o reutilizó.</summary>
    public IReadOnlyList<RfidCountLineTask> Tasks => _tasks;

    public IReadOnlyList<Guid> TaskIds => [.. _tasks.Select(task => task.TaskId)];

    public static RfidCountLine Create(RfidCountResult result, Guid? adjustmentId, IReadOnlyList<Guid>? taskIds = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        var line = new RfidCountLine
        {
            Id = Guid.CreateVersion7(),
            VariantId = result.VariantId,
            TagsRead = result.TagsRead,
            ManualQty = result.ManualQty,
            ExpectedQty = result.ExpectedQty,
            Status = result.Status,
            AdjustmentId = adjustmentId,
        };
        line._tasks.AddRange((taskIds ?? []).Select(RfidCountLineTask.Create));
        return line;
    }
}
