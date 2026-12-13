using Microsoft.EntityFrameworkCore;
using Modules.Identity.Application;
using Modules.Payroll.Application;
using Modules.Tenancy.Domain;
using Modules.Tenancy.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// El nombre de quien actúa en el historial del período: la membresía del tenant de un usuario (<c>Membership.UserId</c>). Calco de
/// <see cref="HrMemberDirectory.FindBySubjectAsync"/>. Sin caché; toda lectura va acotada al tenant. La foto es de la consola: regla
/// interna de <see cref="MemberDisplayName"/> (nombre o correo); sin ninguno, null y <c>PeriodActors</c> pone «Sin nombre».
/// </summary>
internal sealed class PayrollMemberDirectory(TenancyDbContext tenancy, IUserDirectory users) : IPayrollMemberDirectory
{
    public async Task<string?> FindDisplayNameAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken)
    {
        var tenant = new TenantId(tenantId);
        var membership = await tenancy.Memberships.AsNoTracking()
            .Where(candidate => candidate.TenantId == tenant && candidate.UserId == subjectId)
            .OrderBy(candidate => candidate.State)
            .FirstOrDefaultAsync(cancellationToken);
        if (membership is null)
        {
            return null;
        }

        var emails = await MemberDisplayName.EmailsOfUnnamedAsync(
            users, [(membership.UserId, membership.DisplayName)], cancellationToken);
        return MemberDisplayName.ForConsole(membership.DisplayName, emails.GetValueOrDefault(membership.UserId));
    }
}
