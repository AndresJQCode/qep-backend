using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

public sealed record ChangeQuotationClientCommand(
    Guid TenantId,
    Guid QuotationId,
    Guid ClientId) : ICommand<QuotationDto>;

public sealed class ChangeQuotationClientValidator
    : AbstractValidator<ChangeQuotationClientCommand>
{
    public ChangeQuotationClientValidator()
    {
        RuleFor(command => command.ClientId).NotEmpty();
    }
}

/// <summary>
/// US-2 (revisada): cambia el cliente de una cotización editable.
///
/// Caso de uso propio y no un campo más de <see cref="SaveQuotationHandler"/>: el cliente nuevo
/// pasa por la misma puerta que al crear —existe, tiene CUC y está activo
/// (<see cref="QuotationCustomerEligibility"/>)— y el cambio arrastra las partes y los totales,
/// que <c>UpdateDetails</c> no toca. Además deja su propia entrada de historial y de auditoría:
/// "a quién se le cotizó" es justo el dato que después se pregunta.
/// </summary>
public sealed class ChangeQuotationClientHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationCustomerLookup customerLookup,
    IQuotationWithholdingLookup withholdingLookup,
    ITenantClock tenantClock,
    IMembershipDirectory membershipDirectory,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<ChangeQuotationClientCommand> validator,
    ITenantModules tenantModules)
    : ICommandHandler<ChangeQuotationClientCommand, QuotationDto>
{
    public async Task<QuotationDto> HandleAsync(
        ChangeQuotationClientCommand command,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, QuotationsPermissions.QuotationManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        var quotation = await repository.FindAsync(
            command.TenantId, new QuotationId(command.QuotationId), cancellationToken)
            ?? throw QuotationNotFound.For(command.QuotationId);
        await ProjectModuleGuard.EnsureAsync(
            tenantModules, command.TenantId, quotation.Kind, cancellationToken);
        ProjectQuotationGuard.EnsureNotProject(quotation);

        // El candado del cliente nuevo antes de leerlo, y hasta el commit (spec 902).
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.HoldCustomerReferenceAsync(command.TenantId, command.ClientId, cancellationToken);
        var customer = await customerLookup.FindAsync(
            command.TenantId, command.ClientId, cancellationToken);
        QuotationCustomerEligibility.Ensure(customer, command.TenantId, command.ClientId);

        // El nombre del cliente que sale, para que el historial diga "de X a Y" y no dos ids.
        // Una consulta más, y sólo en el cambio de cliente, que no es una operación frecuente.
        var previousNames = await customerLookup.FindNamesAsync(
            command.TenantId, [quotation.ClientId], cancellationToken);
        // A un local **antes** de ChangeClient: despues, quotation.ClientId ya es el nuevo.
        var previousName = previousNames.GetValueOrDefault(quotation.ClientId);

        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);

        // Las tasas del cliente nuevo. Tercer disparador de la re-resolución (spec ReteICA por empresa §7.6): la misma
        // empresa y el mismo municipio, con la lista de agentes del cliente nuevo.
        var taxes = await CustomerTaxSnapshot.ReadAsync(
            withholdingLookup, tenantClock, quotation, command.ClientId, cancellationToken);

        var now = clock.UtcNow;
        var reResolution = quotation.ChangeClient(
            command.ClientId,
            customer.VatSurplus,
            taxes.Withholdings,
            taxes.Municipal,
            updatedBy,
            now);

        repository.AddHistoryEntry(QuotationHistoryEntry.Create(
            QuotationHistoryEntryId.New(),
            quotation.Id,
            QuotationHistoryEventType.Edited,
            updatedBy,
            QuotationChangeSummary.ClientChanged(previousName, customer.Name),
            now));
        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.quotation.client_changed",
            quotation.Id.ToString(),
            "success",
            now);
        // Los porcentajes editados que se pierden con el cliente nuevo se anotan como en la re-resolución (§7.8).
        if (reResolution.DiscardedOverrides.Count > 0)
        {
            QuotationMunicipalHistory.RecordRateEdits(
                repository, auditPublisher, executionContext.SubjectId, command.TenantId, quotation,
                reResolution.DiscardedOverrides, [],
                await HistoryFormat.ReadAsync(tenantDirectory, command.TenantId, cancellationToken), updatedBy, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return quotation.ToDto();
    }
}
