namespace Modules.Wms.Domain.Control;

/// <summary>Una tarea <c>Count</c> que un producto del conteo por RFID dejó o reutilizó (tarjeta 976). Inmutable, como su línea.</summary>
public sealed class RfidCountLineTask
{
    private RfidCountLineTask()
    {
    }

    public Guid TaskId { get; private set; }

    public static RfidCountLineTask Create(Guid taskId) => new() { TaskId = taskId };
}
