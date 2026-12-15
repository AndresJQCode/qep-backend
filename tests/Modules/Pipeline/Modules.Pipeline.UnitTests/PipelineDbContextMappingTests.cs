using Microsoft.EntityFrameworkCore;
using Modules.Pipeline.Infrastructure.Persistence;

namespace Modules.Pipeline.UnitTests;

/// <summary>
/// El modelo de EF de Pipeline contra el snapshot, sin abrir una base (mismo criterio que StorageDbContextMappingTests): que ningún
/// cambio de modelo quede sin migración.
/// </summary>
public sealed class PipelineDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new PipelineDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
