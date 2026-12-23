using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record CreateProjectQuotationCommand(Guid TenantId, CreateProjectQuotationRequest Request)
    : ICommand<ProjectQuotationDto>;

/// <summary>
/// Crea la cotización de proyecto con plan (spec 2026-12-15 §2): el líder la abre directamente, sin ticket, con el cliente, el
/// nombre, lo que pidió el cliente y quién estima. Nace en borrador y en estimación, sin vigencia, sin partes ni cuenta, en la moneda
/// por defecto del tenant y con las retenciones del cliente. El consecutivo y la cotización se confirman juntos, como en
/// <see cref="CreateQuotationHandler"/>: un 422 posterior no gasta un número.
/// </summary>
public sealed class CreateProjectQuotationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationCustomerLookup customerLookup,
    ITenantDefaultCurrency tenantDefaultCurrency,
    IQuotationWithholdingLookup withholdingLookup,
    IQuotationNumberGenerator numberGenerator,
    IDocumentNumberingFormatLookup numberingFormats,
    IQuotationProjectMembers projectMembers,
    IMembershipDirectory membershipDirectory,
    IExecutionContext executionContext,
    ITenantClock tenantClock,
    ITenantModules tenantModules,
    IValidator<CreateProjectQuotationRequest> validator,
    ProjectQuotationComposer composer)
    : ICommandHandler<CreateProjectQuotationCommand, ProjectQuotationDto>
{
    public async Task<ProjectQuotationDto> HandleAsync(
        CreateProjectQuotationCommand command, CancellationToken cancellationToken)
    {
        await ProjectQuotationAccess.EnsureManagerAsync(
            executionContext, tenantModules, command.TenantId, cancellationToken);
        var request = command.Request;
        await validator.ValidateAndThrowAsync(request, cancellationToken);
        var clientId = request.ClientId!.Value;
        var leadId = request.LeadMemberId!.Value;
        var estimatorId = request.EstimatorMemberId!.Value;
        await ProjectPlanMembers.EnsureEligibleAsync(
            projectMembers, command.TenantId, leadId, estimatorId, cancellationToken);
        var customer = await customerLookup.FindAsync(command.TenantId, clientId, cancellationToken);
        QuotationCustomerEligibility.Ensure(customer, command.TenantId, clientId);

        var createdBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var defaultCurrency = Currencies.Normalize(
            await tenantDefaultCurrency.GetAsync(command.TenantId, cancellationToken));
        // El año del consecutivo es el del día del tenant, no el de UTC (spec 2026-09-17, punto 2a).
        var calendar = await tenantClock.GetAsync(command.TenantId, cancellationToken);
        var now = calendar.UtcNow;
        var year = calendar.Today.Year;
        var customerWithholdings = await withholdingLookup.ForCustomerAsync(
            command.TenantId, clientId, country: null, calendar.Today, cancellationToken);
        var format = await numberingFormats.GetAsync(
            command.TenantId, DocumentNumberType.Quotation, cancellationToken);

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var sequence = await numberGenerator.NextAsync(
            command.TenantId, format.IncludeYear ? year : 0, cancellationToken);
        var quotation = Quotation.CreateProjectPlan(
            QuotationId.New(),
            command.TenantId,
            DocumentNumberFormatter.Format(format, year, sequence),
            clientId,
            new MemberId(leadId),
            new ProjectPlanHeader(
                request.Name!.Trim(), request.ClientRequest!.Trim(), estimatorId, request.PromisedOn),
            defaultCurrency,
            customer.VatSurplus,
            customerWithholdings,
            createdBy,
            now);

        repository.Add(quotation);
        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Created,
            createdBy,
            QuotationChangeSummary.Created(customer.Name, quotation.Currency),
            now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.project.created",
            quotation.Id.ToString(),
            "success",
            now);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await composer.ComposeAsync(command.TenantId, quotation, cancellationToken);
    }
}
