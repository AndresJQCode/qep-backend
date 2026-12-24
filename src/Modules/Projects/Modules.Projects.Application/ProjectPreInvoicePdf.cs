using BuildingBlocks.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Projects.Application;

public sealed record GetProjectPreInvoicePdfQuery(Guid TenantId, Guid ProjectId, Guid ChargeId) : IQuery<ProjectPreInvoicePdfFile>;

/// <summary>El PDF de una prefactura y el nombre con que se baja.</summary>
public sealed record ProjectPreInvoicePdfFile(byte[] Content, string FileName);

/// <summary>
/// Baja el PDF de la prefactura más reciente de un cobro, también si ya no es válida (tarjeta 660). Orden: permiso de cobros (403),
/// proyecto 404, cobro 404, sin prefactura 404 y el servicio de PDF 502. No genera una al descargar: un <c>GET</c> no gasta números. No se
/// guarda ni se audita, como las demás descargas.
/// </summary>
public sealed class GetProjectPreInvoicePdfHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    IProjectRepository projects,
    IProjectChargeRepository charges,
    ProjectPreInvoiceDocumentBuilder documentBuilder)
    : IQueryHandler<GetProjectPreInvoicePdfQuery, ProjectPreInvoicePdfFile>
{
    public async Task<ProjectPreInvoicePdfFile> HandleAsync(GetProjectPreInvoicePdfQuery query, CancellationToken cancellationToken)
    {
        await ProjectsAuthorization.EnsureAsync(
            executionContext, tenantModules, query.TenantId, ProjectsPermissions.BillingManage, cancellationToken);

        var project = await projects.FindAsync(query.TenantId, query.ProjectId, cancellationToken)
            ?? throw ProjectsNotFound.Project(query.ProjectId);
        // Se lee antes de componer el detalle: un 404 no cuesta la composición.
        var charge = await charges.FindAsync(query.TenantId, project.Id, query.ChargeId, cancellationToken)
            ?? throw ProjectsNotFound.Charge(query.ChargeId);
        var preInvoice = charge.LatestPreInvoice ?? throw ProjectsNotFound.PreInvoice(charge.Id);

        return await documentBuilder.BuildAsync(project, charge.Id, preInvoice, cancellationToken);
    }
}

/// <summary>
/// Lo que se junta para el documento de una prefactura, del PDF (tarjeta 660) y de la página pública (tarjeta 662). Los montos, las líneas y la
/// empresa salen del mismo detalle del cobro que dibuja la pantalla; el documento de la empresa y del cliente y el formato regional se leen
/// vivos. No trae el logo: cada salida lo pide como lo necesita.
/// </summary>
public sealed class ProjectPreInvoiceDocumentReader(
    ProjectChargeDetailComposer detailComposer,
    IProjectsCustomerLookup customers,
    IProjectsCompanyLookup companies,
    ITenantDirectory tenants,
    ITenantClock tenantClock)
{
    public async Task<ProjectPreInvoicePdfSource> ReadAsync(
        Project project, Guid chargeId, ProjectPreInvoice preInvoice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(preInvoice);

        var tenantId = project.TenantId;
        var detail = await detailComposer.ComposeAsync(tenantId, project, chargeId, cancellationToken);
        var customer = await customers.FindAsync(tenantId, project.CustomerId, cancellationToken);
        var regional = await tenants.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken);
        var calendar = await tenantClock.GetAsync(tenantId, cancellationToken);

        return new ProjectPreInvoicePdfSource(
            preInvoice.Number,
            preInvoice.Status,
            preInvoice.CreatedAt,
            preInvoice.BillingAccount,
            detail,
            project.Name,
            // El nombre es la foto del proyecto, la misma que muestra la pantalla.
            new ProjectPreInvoicePdfParty(project.CustomerName, customer?.IdentificationType, customer?.IdentificationNumber),
            await IssuerAsync(tenantId, detail.BillingCompany, cancellationToken),
            Logo: null,
            regional,
            calendar.TimeZone);
    }

    // Sin empresa que factura, el encabezado lleva el nombre de la empresa de QEP, como la orden de compra.
    private async Task<ProjectPreInvoicePdfParty> IssuerAsync(
        Guid tenantId, ProjectBillingCompanyDto? billing, CancellationToken cancellationToken)
    {
        if (billing is null)
        {
            var name = await tenants.GetDisplayNameAsync(new TenantId(tenantId), cancellationToken);
            return new ProjectPreInvoicePdfParty(name ?? string.Empty, null, null);
        }

        var facts = await companies.FindAsync(tenantId, billing.Id, cancellationToken);
        return new ProjectPreInvoicePdfParty(billing.Name, facts?.DocumentType, facts?.DocumentNumber);
    }
}

/// <summary>Genera el PDF de una prefactura: lo que junta <see cref="ProjectPreInvoiceDocumentReader"/> más el logo de la empresa.</summary>
public sealed class ProjectPreInvoiceDocumentBuilder(
    ProjectPreInvoiceDocumentReader reader,
    IProjectsTenantLogo logos,
    IProjectPreInvoicePdfRenderer renderer)
{
    public async Task<ProjectPreInvoicePdfFile> BuildAsync(
        Project project, Guid chargeId, ProjectPreInvoice preInvoice, CancellationToken cancellationToken)
    {
        var source = await reader.ReadAsync(project, chargeId, preInvoice, cancellationToken);
        var document = ProjectPreInvoicePdfMapper.Map(
            source with { Logo = await logos.FindAsync(project.TenantId, cancellationToken) });

        return await renderer.RenderAsync(document, cancellationToken);
    }
}
