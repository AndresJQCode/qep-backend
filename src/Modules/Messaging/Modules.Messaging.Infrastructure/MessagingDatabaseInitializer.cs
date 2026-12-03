using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Modules.Messaging.Infrastructure.Persistence;
using Modules.Messaging.Infrastructure.Persistence.Migrations;

namespace Modules.Messaging.Infrastructure;

public static class MessagingDatabaseInitializer
{
    /// <summary>
    /// Spec 2026-12-03 (E-2): el tiempo de espera de <see cref="AddMessagesConversationCreatedIndex"/>. Con los 30 s de Npgsql, un índice que
    /// tarde más se corta y queda <c>INVALID</c>. Va a propósito por encima de los 180 s del <c>startupProbe</c>: si cortara antes el cliente,
    /// cada arranque cancelaría la construcción y empezaría de cero.
    /// </summary>
    internal const int IndexCommandTimeoutSeconds = 1800;

    public static async Task InitializeMessagingDatabaseAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MessagingDbContext>();
        await MigrateConversationCreatedIndexAsync(dbContext.Database, cancellationToken);
        await dbContext.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>
    /// Corre aparte la migración del índice, para que su tiempo de espera no sea el de las demás: primero todas las anteriores con el suyo,
    /// y después sólo ella. <b>Migrar a un destino revierte las aplicadas que sean posteriores a él</b>, así que sólo se hace si no hay ninguna;
    /// si la hay, queda para el <c>MigrateAsync</c> normal, con el tiempo de espera de siempre.
    /// </summary>
    private static async Task MigrateConversationCreatedIndexAsync(DatabaseFacade database, CancellationToken cancellationToken)
    {
        const string target = AddMessagesConversationCreatedIndex.Id;
        var applied = await database.GetAppliedMigrationsAsync(cancellationToken);
        if (applied.Any(id => string.CompareOrdinal(id, target) >= 0))
        {
            return;
        }

        var previous = database.GetMigrations().Last(id => string.CompareOrdinal(id, target) < 0);
        await database.MigrateAsync(previous, cancellationToken);

        var defaultTimeout = database.GetCommandTimeout();
        database.SetCommandTimeout(IndexCommandTimeoutSeconds);
        try
        {
            await database.MigrateAsync(target, cancellationToken);
        }
        finally
        {
            database.SetCommandTimeout(defaultTimeout);
        }
    }
}
