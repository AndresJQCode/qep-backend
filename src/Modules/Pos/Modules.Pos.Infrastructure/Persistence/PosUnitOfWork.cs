using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Pos.Application;
using Modules.Pos.Domain;
using Npgsql;

namespace Modules.Pos.Infrastructure.Persistence;

/// <summary>
/// Traduce los errores de base por nombre de índice o constraint, no sólo por SqlState (spec,
/// «Traducción de errores»): hay varios únicos y devolver el código equivocado manda a corregir lo
/// equivocado.
/// </summary>
internal sealed class PosUnitOfWork(PosDbContext dbContext) : IPosUnitOfWork
{
    private const string OneOpenPerCashierIndex = "IX_cash_sessions_one_open_per_cashier";
    private const string SalesPrimaryKey = "PK_sales";
    private const string OneOpenPerTableIndex = "IX_table_checks_one_open_per_table";
    private const string TableChecksPrimaryKey = "PK_table_checks";
    private const string RestaurantFloorsPrimaryKey = "PK_restaurant_floors";
    private const string KitchenRoundsPrimaryKey = "PK_kitchen_rounds";
    private const string RestaurantSettingsPrimaryKey = "PK_restaurant_settings";

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }
        // Primero: DbUpdateConcurrencyException hereda de DbUpdateException.
        catch (DbUpdateConcurrencyException exception)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The cash session changed while the operation was being committed.",
                exception);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, OneOpenPerCashierIndex))
        {
            throw new PosDomainException(
                "pos.session.already_open", "The cashier already has an open cash session.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, SalesPrimaryKey))
        {
            // Interno: PosSaleCheckout lo consume y relee, para la venta de mostrador y la de una mesa. Nunca sale por HTTP.
            throw new PosDomainException("pos.sale.id_taken", "The sale id is already in use.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, OneOpenPerTableIndex))
        {
            throw new PosDomainException("restaurant.table.occupied", "The table already has an open check.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, TableChecksPrimaryKey))
        {
            // Interno: la apertura lo consume y relee. Nunca sale por HTTP.
            throw new PosDomainException("restaurant.check.id_taken", "The check id is already in use.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, KitchenRoundsPrimaryKey))
        {
            throw new PosDomainException("restaurant.check.id_conflict", "The round id belongs to another round.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, RestaurantSettingsPrimaryKey))
        {
            // Interno: UpdateRestaurantSettingsHandler lo consume y reintenta. Nunca sale por HTTP.
            throw new PosDomainException("restaurant.settings.already_created", "The settings row already exists.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception, RestaurantFloorsPrimaryKey))
        {
            // Dos primeros guardados a la vez: todavía no había fila que bloquear.
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The floor changed while the operation was being committed.",
                exception);
        }
    }

    public async Task<IPosTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        new PosTransaction(await dbContext.Database.BeginTransactionAsync(cancellationToken));

    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        if (dbContext.Database.CurrentTransaction is { } transaction)
        {
            await transaction.RollbackAsync(cancellationToken);
            await transaction.DisposeAsync();
        }

        dbContext.ChangeTracker.Clear();
    }

    private static bool IsUniqueViolation(DbUpdateException exception, string constraintName) =>
        exception.InnerException is PostgresException postgres
        && postgres.SqlState == PostgresErrorCodes.UniqueViolation
        && string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal);

    private sealed class PosTransaction(IDbContextTransaction transaction) : IPosTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
