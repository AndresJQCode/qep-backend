using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Invoicing.Infrastructure.Persistence;

namespace Modules.Invoicing.Infrastructure;

public static class InvoicingDatabaseInitializer
{
    public static async Task InitializeInvoicingDatabaseAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<InvoicingDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    }
}
