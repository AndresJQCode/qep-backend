using System.Data.Common;

namespace BuildingBlocks.Infrastructure;

/// <summary>
/// La carrera de escritura, en un solo sitio (tarjeta 692): un interbloqueo (<c>40P01</c>) o una falla de serialización (<c>40001</c>) no son un
/// error del servidor ni un choque con datos que ya existen, sino otra escritura que se cruzó; cada módulo la traduce a 412
/// <c>concurrency.conflict</c> con su propio mensaje. Se busca en toda la cadena de <see cref="Exception.InnerException"/>: la estrategia de
/// ejecución de Npgsql envuelve el error transitorio en un <see cref="InvalidOperationException"/> y <c>SaveChanges</c> lo envuelve otra vez
/// en un <c>DbUpdateException</c>. Se lee por <see cref="DbException.SqlState"/> para no referenciar Npgsql desde acá.
/// </summary>
public static class WriteRaces
{
    private const string DeadlockDetected = "40P01";

    private const string SerializationFailure = "40001";

    public static bool IsRace(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException { SqlState: DeadlockDetected or SerializationFailure })
            {
                return true;
            }
        }

        return false;
    }
}
