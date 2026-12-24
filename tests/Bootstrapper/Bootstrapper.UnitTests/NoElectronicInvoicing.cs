using Modules.Projects.Application;

namespace Bootstrapper.UnitTests;

/// <summary>Las pruebas que sólo leen la foto del cobro no pasan por aquí.</summary>
internal sealed class NoElectronicInvoicing : IProjectChargeElectronicInvoicing
{
    public Task EnsureAccessAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<long> GetVersionAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> IsConfirmedAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<bool> IsMarkedAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task EnsureCanReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task MarkInvoicedAsync(ProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task ReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
