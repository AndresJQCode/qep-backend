using Microsoft.EntityFrameworkCore;
using Modules.Purchases.Infrastructure.Persistence;

namespace Modules.Purchases.UnitTests;

/// <summary>El modelo de EF de Compras contra el snapshot, sin abrir una base (mismo criterio que StorageDbContextMappingTests):
/// ningún cambio de modelo queda sin migración.</summary>
public sealed class PurchasesDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new PurchasesDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
