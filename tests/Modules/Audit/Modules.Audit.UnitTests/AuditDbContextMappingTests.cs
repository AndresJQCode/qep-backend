using Microsoft.EntityFrameworkCore;
using Modules.Audit.Infrastructure.Persistence;

namespace Modules.Audit.UnitTests;

/// <summary>
/// El modelo de EF de Audit contra el snapshot, sin abrir una base (mismo criterio que TenancyDbContextMappingTests): ningún cambio de
/// modelo queda sin migración.
/// </summary>
public sealed class AuditDbContextMappingTests
{
    [Fact]
    public void TheModelHasNoChangesPendingAMigration()
    {
        using var context = new AuditDbContextFactory().CreateDbContext([]);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
