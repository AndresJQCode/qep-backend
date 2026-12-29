using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Modules.Wms.IntegrationTests;

/// <summary>Cuenta los comandos que un <c>DbContext</c> manda a la base (súmalo con <c>AddInterceptors</c>; con
/// <c>ConfigureDbContext</c> se agrega a la configuración de la aplicación). Un host comparte la instancia entre sus hilos.</summary>
internal sealed class CommandCounter : DbCommandInterceptor
{
    private readonly List<string> _reads = [];
    private int _withoutResult;

    /// <summary>Los textos de los comandos con lector (así guarda <c>SaveChanges</c> sus lotes); no trae los comandos sin resultado.</summary>
    public IReadOnlyList<string> Reads
    {
        get
        {
            lock (_reads)
            {
                return [.. _reads];
            }
        }
    }

    /// <summary>Los comandos de <see cref="Reads"/> y los sin resultado. No ve los escalares ni los síncronos.</summary>
    public int Count
    {
        get
        {
            lock (_reads)
            {
                return _reads.Count + _withoutResult;
            }
        }
    }

    public void Clear()
    {
        lock (_reads)
        {
            _reads.Clear();
            _withoutResult = 0;
        }
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        lock (_reads)
        {
            _reads.Add(command.CommandText);
        }

        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        lock (_reads)
        {
            _withoutResult++;
        }

        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }
}
