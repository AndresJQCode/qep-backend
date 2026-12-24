using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>Las pruebas que sólo leen la foto del cobro no pasan por aquí.</summary>
internal sealed class NoElectronicInvoicing : IProjectChargeElectronicInvoicing
{
    public Task EnsureAccessAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<long> GetVersionAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> IsMarkedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task EnsureCanReleaseInvoiceAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task MarkInvoicedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task ReleaseInvoiceAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
