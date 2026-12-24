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
    public Task EnsureAccessAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        ReadAsync(tenantId, projectId, chargeId, cancellationToken);

    public async Task<long> GetVersionAsync(Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken) =>
        (await ReadAsync(tenantId, projectId, chargeId, cancellationToken)).Version;

    public async Task<bool> IsMarkedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        (await ReadAsync(tenantId, projectId, chargeId, cancellationToken)).CarriesElectronicInvoice(number);

    public async Task EnsureCanReleaseInvoiceAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken) =>
        (await ReadAsync(tenantId, projectId, chargeId, cancellationToken)).EnsureElectronicInvoiceReleasable(number);

    public async Task MarkInvoicedAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, DateTimeOffset issuedAt, CancellationToken cancellationToken)
    {
        await EnsureProjectAsync(tenantId, projectId, cancellationToken);
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);
        var issuedOn = DateOnly.FromDateTime(calendar.ToLocal(issuedAt).DateTime);
        await ChangeAsync(
            tenantId,
            projectId,
            chargeId,
            (charge, now) => charge.MarkInvoicedElectronically(number, issuedOn, now),
            ProjectsAuditActions.ChargeInvoiceSet,
            ProjectChargeWriter.InvoiceSetFields,
            cancellationToken);
    }

    public async Task ReleaseInvoiceAsync(
        Guid tenantId, Guid projectId, Guid chargeId, string number, CancellationToken cancellationToken)
    {
        await EnsureProjectAsync(tenantId, projectId, cancellationToken);
        await ChangeAsync(
            tenantId,
            projectId,
            chargeId,
            (charge, now) => charge.ReleaseElectronicInvoice(number, now),
            ProjectsAuditActions.ChargeInvoiceRemoved,
            ProjectChargeWriter.InvoiceRemovedFields,
            cancellationToken);
    }

    private async Task EnsureProjectAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, tenantId, ProjectsPermissions.BillingManage, cancellationToken);
        _ = await projects.FindAsync(tenantId, projectId, cancellationToken) ?? throw ProjectsNotFound.Project(projectId);
    }

    private async Task<ProjectCharge> ReadAsync(
        Guid tenantId, Guid projectId, Guid chargeId, CancellationToken cancellationToken)
    {
        await EnsureProjectAsync(tenantId, projectId, cancellationToken);
        var all = await charges.ListByProjectAsync(tenantId, projectId, cancellationToken);
        return all.FirstOrDefault(charge => charge.Id == chargeId) ?? throw ProjectsNotFound.Charge(chargeId);
    }

    private async Task ChangeAsync(
        Guid tenantId,
        Guid projectId,
        Guid chargeId,
        Func<ProjectCharge, DateTimeOffset, bool> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken)
    {
        try
        {
            await ChangeAndSaveAsync(tenantId, projectId, chargeId, change, auditAction, auditFields, cancellationToken);
            return;
        }
        catch (RequestConcurrencyException)
        {
            unitOfWork.DiscardPendingChanges();
        }

        try
        {
            await ChangeAndSaveAsync(tenantId, projectId, chargeId, change, auditAction, auditFields, cancellationToken);
        }
        catch (RequestConcurrencyException)
        {
            unitOfWork.DiscardPendingChanges();
            throw;
        }
    }

    private async Task ChangeAndSaveAsync(
        Guid tenantId,
        Guid projectId,
        Guid chargeId,
        Func<ProjectCharge, DateTimeOffset, bool> change,
        string auditAction,
        string[] auditFields,
        CancellationToken cancellationToken)
    {
        var charge = await charges.FindAsync(tenantId, projectId, chargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(chargeId);
        var now = clock.UtcNow;
        if (!change(charge, now))
        {
            return;
        }

        auditPublisher.Publish(
            tenantId,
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
