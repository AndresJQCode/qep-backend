using System.Text.Json;

namespace BuildingBlocks.Infrastructure;

/// <summary>
/// La lectura de varias filas cuando un dato guardado de una puede no leerse, en un solo sitio (tarjeta 812). Un jsonb que no corresponde a su
/// tipo (un nombre de enum desconocido, por ejemplo) tumba la consulta entera al materializar: sólo entonces se relee de a una, para omitir la
/// rota y que no deje sin respuesta a las demás. Una falla de base o de conexión y una cancelación no son un dato roto: suben.
/// </summary>
public static class ReadableRows
{
    /// <param name="ids">Sin ninguno no se consulta.</param>
    /// <param name="query">La consulta por lote. Con datos sanos corre una sola vez, con todos los ids; las filas salen en el orden en que ella
    /// las devuelva.</param>
    /// <param name="onUnreadable">Recibe el id de cada fila omitida y el nombre del tipo de la excepción. Nunca el mensaje, que puede traer el
    /// dato.</param>
    public static async Task<IReadOnlyList<TRow>> ReadAsync<TId, TRow>(
        TId[] ids,
        Func<TId[], CancellationToken, Task<List<TRow>>> query,
        Action<TId, string> onUnreadable,
        CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
        {
            return [];
        }

        try
        {
            return await query(ids, cancellationToken);
        }
        catch (Exception exception) when (IsUnreadable(exception))
        {
            var rows = new List<TRow>();
            foreach (var id in ids)
            {
                try
                {
                    rows.AddRange(await query([id], cancellationToken));
                }
                catch (Exception single) when (IsUnreadable(single))
                {
                    onUnreadable(id, single.GetBaseException().GetType().Name);
                }
            }

            return rows;
        }
    }

    private static bool IsUnreadable(Exception exception) => exception is JsonException || exception.GetBaseException() is JsonException;
}
