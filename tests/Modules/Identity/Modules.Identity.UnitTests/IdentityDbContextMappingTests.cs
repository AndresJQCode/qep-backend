using Microsoft.EntityFrameworkCore;
using Modules.Identity.Infrastructure.Persistence;

namespace Modules.Identity.UnitTests;

/// <summary>
/// El modelo de EF de Identity contra el snapshot, sin abrir una base (mismo criterio que PipelineDbContextMappingTests): que ningún
/// cambio de modelo quede sin migración.
/// </summary>
public sealed class IdentityDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new IdentityDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
