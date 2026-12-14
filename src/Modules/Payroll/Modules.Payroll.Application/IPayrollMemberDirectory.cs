namespace Modules.Payroll.Application;

/// <summary>Puerto hacia las membresías del tenant (Tenancy): quien actúa en el historial del período y quien consulta su saldo.</summary>
public interface IPayrollMemberDirectory
{
    /// <summary>El nombre de la membresía del tenant de un usuario; nulo si el usuario no tiene membresía en el tenant.</summary>
    Task<string?> FindDisplayNameAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken);

    /// <summary>La membresía del usuario en el tenant: con ella se llega a su ficha de Hr. Nulo si no tiene ninguna.</summary>
    Task<Guid?> FindMembershipIdAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken);
}
