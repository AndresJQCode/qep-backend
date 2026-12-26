namespace Modules.Payroll.Application;

public interface IPayrollUnitOfWork
{
    /// <summary>
    /// Guarda y, si hay una transacción abierta con <see cref="BeginTransactionAsync"/>, la confirma (soltando sus candados). Sin
    /// ella guarda como siempre.
    /// </summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Envía lo acumulado a la transacción de <see cref="BeginTransactionAsync"/> sin confirmarla, y traduce los errores igual que
    /// <see cref="SaveChangesAsync"/>. Sin transacción abierta lanza <see cref="InvalidOperationException"/>: confirmaría en silencio.
    /// </summary>
    Task FlushAsync(CancellationToken cancellationToken);

    /// <summary>Suelta lo rastreado sin guardarlo, por ejemplo tras un <see cref="FlushAsync"/> que falló.</summary>
    void DiscardPendingChanges();

    /// <summary>Abre la transacción que confirma <see cref="SaveChangesAsync"/>; si se descarta sin guardar, se deshace.</summary>
    Task<IAsyncDisposable> BeginTransactionAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Toma, dentro de la transacción de <see cref="BeginTransactionAsync"/>, el candado que serializa el alta de solicitudes de
    /// vacaciones compensadas de un empleado en una compañía, hasta el commit. Va antes de leer el saldo: dos altas a la vez
    /// no pueden pasar las dos el tope de la mitad. También serializa las aprobaciones que gastan saldo (compensadas y
    /// disfrutadas) del mismo empleado y compañía, que vuelven a mirar ese tope.
    /// </summary>
    Task LockCompensationRequestsAsync(Guid tenantId, Guid companyId, Guid employeeId, CancellationToken cancellationToken);
}
