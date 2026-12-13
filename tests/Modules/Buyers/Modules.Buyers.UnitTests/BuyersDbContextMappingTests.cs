using Microsoft.EntityFrameworkCore;
using Modules.Buyers.Infrastructure.Persistence;

namespace Modules.Buyers.UnitTests;

/// <summary>El modelo de EF de Buyers contra el snapshot, sin abrir una base (mismo criterio que PurchasesDbContextMappingTests):
/// ningún cambio de modelo queda sin migración.</summary>
public sealed class BuyersDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new BuyersDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
