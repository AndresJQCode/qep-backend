using BuildingBlocks.Application;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record ExportProjectQuotationPdfCommand(Guid TenantId, Guid QuotationId)
    : ICommand<QuotationPdfExportDto>;

/// <summary>
/// El PDF de una cotización con plan (spec 2026-12-15 de precio, CA-6): lo que ve el cliente, para quien gestiona
/// (<c>projects.manage</c>, no <c>quotations.quotation.read</c>: el permiso de las rutas de noviembre no protege precios de proyecto, y
/// la guarda de proyecto prohíbe esa ruta a propósito). Sale en <c>Ready</c>, <c>Sent</c> y <c>Approved</c>; en otra etapa es
/// <c>stage_invalid</c>. El documento lo arma <see cref="QuotationPdfProvider"/> desde <see cref="ProjectClientView"/> y se regenera sólo
/// cuando la versión cambió.
/// </summary>
public sealed class ExportProjectQuotationPdfHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationPdfProvider pdfProvider,
    IQuotationPdfStorage storage,
    IExecutionContext executionContext,
    ITenantDirectory tenantDirectory,
    ITenantModules tenantModules)
    : ICommandHandler<ExportProjectQuotationPdfCommand, QuotationPdfExportDto>
{
    public async Task<QuotationPdfExportDto> HandleAsync(
        ExportProjectQuotationPdfCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var quotation = await ProjectQuotationLoader.LoadAsync(
            repository, command.TenantId, command.QuotationId, cancellationToken);
        quotation.EnsureProjectPdfAvailable();

        var pdf = await pdfProvider.EnsureCurrentAsync(quotation, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        // El nombre de la descarga en el idioma del tenant, como el membrete (spec 2026-11-22, i18n).
        var regional = await tenantDirectory.GetRegionalSettingsAsync(
            new Modules.Tenancy.Domain.TenantId(command.TenantId), cancellationToken);
        var url = await storage.CreateDownloadUrlAsync(
            pdf.StorageKey,
            QuotationPdfFileName.For(QuotationPdfKind.Quotation, quotation.QuotationNumber, regional?.Language),
            cancellationToken);

        return new QuotationPdfExportDto(url, pdf.GeneratedAt);
    }
}
