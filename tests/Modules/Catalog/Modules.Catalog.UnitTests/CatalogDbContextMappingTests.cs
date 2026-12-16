using Microsoft.EntityFrameworkCore;
using Modules.Catalog.Infrastructure.Persistence;

namespace Modules.Catalog.UnitTests;

/// <summary>El modelo de EF de Catalog contra el snapshot, sin abrir una base (mismo criterio que BuyersDbContextMappingTests):
/// ningún cambio de modelo queda sin migración.</summary>
public sealed class CatalogDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
