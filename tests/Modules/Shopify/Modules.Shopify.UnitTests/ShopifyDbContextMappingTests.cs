using Microsoft.EntityFrameworkCore;
using Modules.Shopify.Infrastructure.Persistence;

namespace Modules.Shopify.UnitTests;

/// <summary>
/// El modelo de EF de Shopify contra el snapshot, sin abrir una base (mismo criterio que StorageDbContextMappingTests): ningún cambio
/// de modelo queda sin migración.
/// </summary>
public sealed class ShopifyDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new ShopifyDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
