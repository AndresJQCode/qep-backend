using Microsoft.EntityFrameworkCore;
using Modules.Messaging.Infrastructure.Persistence;

namespace Modules.Messaging.UnitTests;

/// <summary>
/// El modelo de EF de Messaging contra el snapshot, sin abrir una base (mismo criterio que StorageDbContextMappingTests): ningún cambio
/// de modelo queda sin migración.
/// </summary>
public sealed class MessagingDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new MessagingDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
