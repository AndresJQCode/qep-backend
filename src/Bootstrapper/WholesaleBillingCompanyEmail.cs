using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Modules.Companies.Application;
using Modules.Companies.Infrastructure.Persistence;
using Modules.Wholesale.Application;
using Modules.Wholesale.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Wholesale → Companies: llena el correo que le falta a la empresa facturadora (spec 2026-12-08). Escribe con el servicio de
/// Companies (<see cref="ICompanyEmailCompletion"/>), que audita en su outbox.
///
/// **Corre sobre la conexión y la transacción del <see cref="WholesaleDbContext"/> del scope**: el
/// <see cref="CompaniesDbContext"/> se enrola en ellas, como en <see cref="WholesaleSupplierLinker"/>, así que la empresa, su
/// auditoría y la invitación confirman juntas o ninguna. Después del commit ese <see cref="CompaniesDbContext"/> apunta a una
/// transacción terminada: nada más en el scope debe usarlo.
/// </summary>
internal sealed class WholesaleBillingCompanyEmail(
    ICompanyEmailCompletion completion,
    WholesaleDbContext wholesale,
    CompaniesDbContext companies) : IWholesaleBillingCompanyEmail
{
    public async Task FillMissingAsync(
        Guid tenantId, Guid companyId, string email, Guid actorUserId, CancellationToken cancellationToken)
    {
        var transaction = wholesale.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Filling the company email must run inside the Wholesale transaction.");

        companies.Database.SetDbConnection(wholesale.Database.GetDbConnection(), contextOwnsConnection: false);
        await companies.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
        await completion.FillMissingEmailAsync(tenantId, companyId, email, actorUserId, cancellationToken);
    }
}
