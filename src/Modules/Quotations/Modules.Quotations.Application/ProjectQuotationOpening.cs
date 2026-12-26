using BuildingBlocks.Application;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>De qué cotización sale la nueva y con qué clave se reconoce el reintento.</summary>
public sealed record ProjectQuotationSource(string QuotationNumber, string ExternalKey);

/// <summary>Con qué nace una cotización de proyecto.</summary>
public sealed record ProjectQuotationOpeningInput(
    Guid TenantId,
    Guid ClientId,
    MemberId LeadId,
    ProjectPlanHeader Header,
    ProjectPlanScope Scope,
    MemberId CreatedBy);

/// <summary>
/// El alta única de una cotización de proyecto con plan: la usan crear y duplicar, para que la numeración, las
/// retenciones, el historial y la auditoría no se desincronicen. Nace en la moneda por defecto del tenant y con las
/// retenciones del cliente. El consecutivo y la cotización se confirman juntos (<see cref="KeyedQuotationCommit"/>): un 422
/// posterior no gasta un número. La autorización y quién puede ser líder o estimador los revisa quien llama. Público porque
/// el composition root lo registra.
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
    /// <summary>El alta de una cotización nueva. Sus errores de cliente no marcan campo.</summary>
    public async Task<Quotation> OpenAsync(ProjectQuotationOpeningInput input, CancellationToken cancellationToken)
    {
        var opened = await CommitAsync(
            input,
            new Opening(null, "quotation.project.created", null, QuotationChangeSummary.Created),
            cancellationToken);
        return opened ?? throw new InvalidOperationException("Only an opening with an external key can lose its race.");
    }

    /// <summary>El alta de la copia de otra cotización. Sus errores de cliente marcan <c>CustomerId</c>. Devuelve
    /// <c>null</c> sólo si otra petición con la misma clave guardó primero: no queda nada a medias y quien llama lee a la
    /// ganadora.</summary>
    public Task<Quotation?> OpenCopyAsync(
        ProjectQuotationOpeningInput input, ProjectQuotationSource source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return CommitAsync(
            input,
            new Opening(
                source.ExternalKey,
                "quotation.project.duplicated",
                "CustomerId",
                (customerName, currency) =>
                    QuotationChangeSummary.ProjectDuplicated(source.QuotationNumber, customerName, currency)),
            cancellationToken);
    }

    private async Task<Quotation?> CommitAsync(
        ProjectQuotationOpeningInput input, Opening opening, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        var customer = await customerLookup.FindAsync(input.TenantId, input.ClientId, cancellationToken);
        QuotationCustomerEligibility.Ensure(customer, input.TenantId, input.ClientId, opening.CustomerField);
        var defaultCurrency = Currencies.Normalize(
            await tenantDefaultCurrency.GetAsync(input.TenantId, cancellationToken));

        try
        {
            return await KeyedQuotationCommit.CommitAsync(
                repository, unitOfWork, numberGenerator, numberingFormats, tenantClock, input.TenantId, opening.ExternalKey,
                async (quotationNumber, today, now) =>
                {
                    await EnsureWithinCreationLimitAsync(input, opening.ExternalKey, now, cancellationToken);
                    var customerWithholdings = await withholdingLookup.ForCustomerAsync(
                        input.TenantId, input.ClientId, country: null, today, cancellationToken);
                    var quotation = Quotation.CreateProjectPlan(
                        QuotationId.New(),
                        input.TenantId,
                        quotationNumber,
                        input.ClientId,
                        input.LeadId,
                        input.Header,
                        defaultCurrency,
                        customer.VatSurplus,
                        customerWithholdings,
                        input.CreatedBy,
                        now,
                        input.Scope);
                    if (opening.ExternalKey is { } key)
                    {
                        quotation.AssignExternalKey(key);
                    }

                    return quotation;
                },
                (quotation, now) =>
                {
                    repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                        QuotationHistoryEntryId.New(),
                        quotation.Id,
                        QuotationHistoryEventType.Created,
                        input.CreatedBy,
                        opening.HistoryText(customer.Name, quotation.Currency),
                        now));
                    auditPublisher.Publish(
                        input.TenantId,
                        executionContext.SubjectId,
                        opening.AuditAction,
                        quotation.Id.ToString(),
                        "success",
                        now);
                },
                cancellationToken);
        }
        catch (QuotationsDomainException error)
            when (opening.CustomerField is not null && error.Code == QuotationCustomerEligibility.NotFoundCode)
        {
            // El cliente se borró o se fusionó mientras se guardaba: el candado de la unidad de trabajo no sabe qué
            // formulario llamó, así que aquí se marca el selector del cliente.
            throw QuotationCustomerEligibility.NotFound(opening.CustomerField);
        }
    }

    // Spec 814: se cuenta dentro de la transacción, ya con el candado de la fila del consecutivo, para que dos altas a la
    // vez no lean el mismo número; al rechazar, el consecutivo vuelve atrás.
    // Límite aceptado: el candado es la fila (empresa, año), así que dos altas simultáneas justo en el cambio de año del
    // formato (o al cambiar IncludeYear) bloquean filas distintas y pueden pasar del tope por las que coincidan.
    private async Task EnsureWithinCreationLimitAsync(
        ProjectQuotationOpeningInput input, string? externalKey, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var creations = await repository.ListProjectPlanCreationsSinceAsync(
            input.TenantId, input.CreatedBy, now - ProjectQuotationCreationLimit.Window, cancellationToken);
        // Con la clave ya guardada no es una copia nueva: el índice cierra la carrera y quien llama lee a la ganadora.
        if (ProjectQuotationCreationLimit.RetryAfter(creations, now) is { } wait
            && (externalKey is null
                || await repository.FindByExternalKeyAsync(input.TenantId, externalKey, cancellationToken) is null))
        {
            throw new ProjectQuotationCreationLimitException(wait);
        }
    }

    /// <summary>En qué se distinguen crear y duplicar: la clave, la auditoría, el campo del cliente y el historial.</summary>
    private sealed record Opening(
        string? ExternalKey, string AuditAction, string? CustomerField, Func<string, string, string> HistoryText);
}
