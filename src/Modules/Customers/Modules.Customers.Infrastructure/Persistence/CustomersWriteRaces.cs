using BuildingBlocks.Application;
using BuildingBlocks.Infrastructure;

namespace Modules.Customers.Infrastructure.Persistence;

/// <summary>
/// Traduce la carrera de escritura (<see cref="WriteRaces.IsRace"/>: un deadlock <c>40P01</c> o una falla de serialización <c>40001</c>) a 412
/// <c>concurrency.conflict</c> con el mensaje de Clientes (el frontend vuelve a pedir la vista previa), no 500 ni 409. La fusión (spec
/// 2026-10-24 §3.2) es la que más la arriesga: toca filas de diez tablas de seis esquemas en una sola transacción. La regla de qué es una
/// carrera vive en <c>BuildingBlocks.Infrastructure</c> (tarjeta 692); acá queda <see cref="ToConflict"/> y <see cref="RunAsync"/>, que usan
/// <see cref="CustomersUnitOfWork"/>, <see cref="CustomerMergeStore"/> y <c>Bootstrapper.CustomerMergeReferences</c> (el SQL de los otros
/// módulos, que no pasa por el unit of work). Vive en Infrastructure porque usa <c>BuildingBlocks.Infrastructure</c> (<see cref="WriteRaces"/>), que Application no referencia: sólo referencia <c>BuildingBlocks.Application</c>.
/// </summary>
public static class CustomersWriteRaces
{
    public static RequestConcurrencyException ToConflict(Exception exception) =>
        new("concurrency.conflict", "Another write raced with this one. Reload and try again.", exception);

    /// <summary>Corre <paramref name="write"/> y traduce la carrera; cualquier otro error sale tal cual.</summary>
    public static async Task RunAsync(Func<Task> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        try
        {
            await write();
        }
        catch (Exception exception) when (WriteRaces.IsRace(exception))
        {
            throw ToConflict(exception);
        }
    }

    /// <summary>Lo mismo, para la escritura o la lectura con candados que devuelve algo (el borrado de clientes, spec 2026-11-10).</summary>
    public static async Task<T> RunAsync<T>(Func<Task<T>> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        try
        {
            return await write();
        }
        catch (Exception exception) when (WriteRaces.IsRace(exception))
        {
            throw ToConflict(exception);
        }
    }
}
