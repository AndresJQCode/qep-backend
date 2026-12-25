using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.Application;

/// <inheritdoc cref="IProjectChargeElectronicInvoicing"/>
/// <remarks>
/// Las lecturas van sin seguimiento: se hacen antes del candado y de la llamada al proveedor, y una instancia rastreada se quedaría con los
/// valores viejos para el resto de la petición. Marcar y soltar reintentan una vez si la versión choca, como
/// <c>ExternalOrderInvoicingService</c>: la factura ya existe afuera y otra escritura del cobro no puede impedir la marca.
/// </remarks>
public sealed class ProjectChargeElectronicInvoicing(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectChargeRepository charges,
    IProjectsUnitOfWork unitOfWork,
    IProjectsAuditPublisher auditPublisher,
    IClock clock,
    ITenantClock tenantClock) : IProjectChargeElectronicInvoicing
{
    public Task EnsureAccessAsync(ProjectChargeKey key, CancellationToken cancellationToken) => ReadAsync(key, cancellationToken);

    public async Task<long> GetVersionAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
        (await ReadAsync(key, cancellationToken)).Version;

    public async Task<bool> IsConfirmedAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
        (await ReadAsync(key, cancellationToken)).Status == ProjectChargeStatus.Confirmed;

    public async Task<bool> IsMarkedAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        (await ReadAsync(key, cancellationToken)).CarriesElectronicInvoice(number);

    public async Task EnsureCanReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken) =>
        (await ReadAsync(key, cancellationToken)).EnsureElectronicInvoiceReleasable(number);

    public async Task MarkInvoicedAsync(
        ProjectChargeKey key, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        await EnsureProjectAsync(key, cancellationToken);
        var calendar = await tenantClock.GetAsync(key.TenantId, cancellationToken);
        var issuedOn = DateOnly.FromDateTime(calendar.ToLocal(issuedAt).DateTime);
        await ChangeAsync(
            key,
            // El responsable se lee en cada intento, después de la llamada al proveedor (tarjeta 817).
            async (charge, now) => charge.MarkInvoicedElectronically(
                number, issuedOn, await ResponsibleAsync(key, cancellationToken), now),
            ProjectsAuditActions.ChargeInvoiceSet,
            ProjectChargeWriter.InvoiceSetFields,
            cancellationToken);
    }

    public async Task ReleaseInvoiceAsync(ProjectChargeKey key, string number, CancellationToken cancellationToken)
    {
        await EnsureProjectAsync(key, cancellationToken);
        await ChangeAsync(
            key,
            (charge, now) => Task.FromResult(charge.ReleaseElectronicInvoice(number, now)),
            ProjectsAuditActions.ChargeInvoiceRemoved,
            ProjectChargeWriter.InvoiceRemovedFields,
            cancellationToken);
    }

    private async Task EnsureProjectAsync(ProjectChargeKey key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, key.TenantId, ProjectsPermissions.BillingManage, cancellationToken);
        _ = await projects.FindAsync(key.TenantId, key.ProjectId, cancellationToken) ?? throw ProjectsNotFound.Project(key.ProjectId);
    }

    private async Task<Guid> ResponsibleAsync(ProjectChargeKey key, CancellationToken cancellationToken) =>
        await projects.FindResponsibleAsync(key.TenantId, key.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(key.ProjectId);

    private async Task<ProjectCharge> ReadAsync(ProjectChargeKey key, CancellationToken cancellationToken)
    {
        await EnsureProjectAsync(key, cancellationToken);
        return await charges.FindUntrackedAsync(key.TenantId, key.ProjectId, key.ChargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(key.ChargeId);
    }

    private async Task ChangeAsync(
        ProjectChargeKey key,
        Func<ProjectCharge, DateTimeOffset, Task<bool>> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken)
    {
        try
        {
            await ChangeAndSaveAsync(key, change, auditAction, auditFields, cancellationToken);
            return;
        }
        catch (RequestConcurrencyException)
        {
            unitOfWork.DiscardPendingChanges();
        }

        try
        {
            await ChangeAndSaveAsync(key, change, auditAction, auditFields, cancellationToken);
        }
        catch (RequestConcurrencyException)
        {
            unitOfWork.DiscardPendingChanges();
            throw;
        }
    }

    private async Task ChangeAndSaveAsync(
        ProjectChargeKey key,
        Func<ProjectCharge, DateTimeOffset, Task<bool>> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken)
    {
        var charge = await charges.FindAsync(key.TenantId, key.ProjectId, key.ChargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(key.ChargeId);
        var now = clock.UtcNow;
        if (!await change(charge, now))
        {
            return;
        }

        auditPublisher.Publish(
            key.TenantId,
            executionContext.SubjectId,
            auditAction,
            ProjectsAuditActions.Resources.Charge,
            charge.Id.ToString(),
            "success",
            auditFields,
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
