using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>De qué cotización sale la nueva y con qué clave se reconoce el reintento.</summary>
public sealed record ProjectQuotationSource(string QuotationNumber, string ExternalKey);

/// <summary>Con qué nace una cotización de proyecto. <paramref name="Source"/> sólo viene al duplicar.</summary>
public sealed record ProjectQuotationOpeningInput(
    Guid TenantId,
    Guid ClientId,
    MemberId LeadId,
    ProjectPlanHeader Header,
    ProjectPlanScope Scope,
    MemberId CreatedBy,
    ProjectQuotationSource? Source = null);

/// <summary>
/// El alta única de una cotización de proyecto con plan: la usan crear y duplicar, para que la numeración, las
/// retenciones, el historial y la auditoría no se desincronicen. Nace en la moneda por defecto del tenant y con las
/// retenciones del cliente. El consecutivo y la cotización se confirman juntos, como en
/// <see cref="CreateQuotationHandler"/>: un 422 posterior no gasta un número. La autorización y quién puede ser líder o
/// estimador los revisa quien llama. Público porque el composition root lo registra.
/// </summary>
public sealed class ProjectQuotationOpening(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationCustomerLookup customerLookup,
    ITenantDefaultCurrency tenantDefaultCurrency,
    IQuotationWithholdingLookup withholdingLookup,
    IQuotationNumberGenerator numberGenerator,
    IDocumentNumberingFormatLookup numberingFormats,
    ITenantClock tenantClock,
    IExecutionContext executionContext)
{
    /// <summary>Devuelve <c>null</c> sólo si <see cref="ProjectQuotationOpeningInput.Source"/> trae clave y otra petición
    /// con esa clave guardó primero: la transacción ya se deshizo (el consecutivo vuelve atrás, sin huecos) y quien llama
    /// lee a la ganadora.</summary>
    public async Task<Quotation?> OpenAsync(ProjectQuotationOpeningInput input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var source = input.Source;
        var customer = await customerLookup.FindAsync(input.TenantId, input.ClientId, cancellationToken);
        // Sólo al duplicar el 422 marca el campo: el contrato de crear no cambia.
        QuotationCustomerEligibility.Ensure(
            customer, input.TenantId, input.ClientId, source is null ? null : "CustomerId");

        var defaultCurrency = Currencies.Normalize(
            await tenantDefaultCurrency.GetAsync(input.TenantId, cancellationToken));
        // El año del consecutivo es el del día del tenant, no el de UTC (spec 2026-09-17, punto 2a).
        var calendar = await tenantClock.GetAsync(input.TenantId, cancellationToken);
        var now = calendar.UtcNow;
        var year = calendar.Today.Year;
        var customerWithholdings = await withholdingLookup.ForCustomerAsync(
            input.TenantId, input.ClientId, country: null, calendar.Today, cancellationToken);
        var format = await numberingFormats.GetAsync(
            input.TenantId, DocumentNumberType.Quotation, cancellationToken);

        var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        try
        {
            var sequence = await numberGenerator.NextAsync(
                input.TenantId, format.IncludeYear ? year : 0, cancellationToken);
            var quotation = Quotation.CreateProjectPlan(
                QuotationId.New(),
                input.TenantId,
                DocumentNumberFormatter.Format(format, year, sequence),
                input.ClientId,
                input.LeadId,
                input.Header,
                defaultCurrency,
                customer.VatSurplus,
                customerWithholdings,
                input.CreatedBy,
                now,
                input.Scope);
            if (source is not null)
            {
                quotation.AssignExternalKey(source.ExternalKey);
            }

            repository.Add(quotation);
            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(),
                quotation.Id,
                QuotationHistoryEventType.Created,
                input.CreatedBy,
                source is null
                    ? QuotationChangeSummary.Created(customer.Name, quotation.Currency)
                    : QuotationChangeSummary.ProjectDuplicated(source.QuotationNumber, customer.Name, quotation.Currency),
                now));
            auditPublisher.Publish(
                input.TenantId,
                executionContext.SubjectId,
                source is null ? "quotation.project.created" : "quotation.project.duplicated",
                quotation.Id.ToString(),
                "success",
                now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return quotation;
        }
        catch (QuotationsDomainException error)
            when (source is not null && error.Code == QuotationCustomerEligibility.NotFoundCode)
        {
            // El cliente se borró o se fusionó mientras se guardaba: el candado de la unidad de trabajo no sabe qué
            // formulario llamó, así que al duplicar se marca aquí el selector del cliente.
            throw QuotationCustomerEligibility.NotFound("CustomerId");
        }
        catch (QuotationsDomainException error)
            when (source is not null && error.Code == ExternalQuotationErrors.ExternalKeyTaken)
        {
            // Otra petición con la misma clave guardó primero y el índice cerró la carrera. La transacción se deshace en
            // el finally antes de que quien llama lea a la ganadora.
        }
        finally
        {
            await transaction.DisposeAsync();
        }

        // Lo que quedó pendiente del intento fallido (la cotización, su historial y la auditoría) no debe volver a
        // intentarse en el próximo guardado de este scope.
        unitOfWork.DiscardPendingChanges();
        return null;
    }
}
