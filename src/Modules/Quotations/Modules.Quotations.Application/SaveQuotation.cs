using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Quotations.Application;

/// <summary>
/// Guarda de una vez todo lo que el editor de la cotización cambió —encabezado y productos— en una
/// sola escritura. <paramref name="ExpectedVersion"/> es el <c>If-Match</c>: el
/// <c>Quotation.Version</c> que la pantalla cargó.
///
/// Convive con <c>PATCH /quotations/{quotationId}</c> y con los endpoints de línea, que siguen
/// intactos: el frontend migra cuando quiera.
/// </summary>
public sealed record SaveQuotationCommand(
    Guid TenantId,
    Guid QuotationId,
    long ExpectedVersion,
    DateOnly? ValidUntil,
    string? PaymentMethod,
    string? Notes,
    QuotationPartiesRequest? Parties,
    QuotationBillingAccountRequest? BillingAccount,
    IReadOnlyList<QuotationItemAddition> Items,
    int? GlobalScaleFloor,
    bool IsRetail,
    ShippingRequest? Shipping = null,
    OperationCityChoice OperationCity = default,
    IReadOnlyList<WithholdingPercentageRequest>? WithholdingPercentages = null,
    IReadOnlyList<string>? ClearedWithholdingTypes = null,
    // Spec 2026-12-05: el medio de pago del cuerpo, sin validar; ver PaymentModeChoice.
    string? PaymentMode = null) : ICommand<QuotationDto>, IQuotationEdits;

public sealed class SaveQuotationValidator : QuotationEditsValidator<SaveQuotationCommand>;

/// <summary>
/// Todo sobre el agregado rastreado y un único <c>SaveChangesAsync</c>, así que una falla en
/// cualquier paso no deja nada a medio guardar — antes, guardar el encabezado y tres cambios de
/// línea eran cuatro viajes a la base, cada uno con su propia versión y su propia chance de chocar
/// contra otra pestaña.
///
/// El historial y la auditoría son los mismos que emiten los endpoints que esto reemplaza
/// (<c>AddQuotationItemHandler</c>, <c>UpdateQuotationItemHandler</c>,
/// <c>RemoveQuotationItemHandler</c>): la línea de tiempo de una cotización no puede depender de
/// por qué endpoint entró el cambio.
/// </summary>
public sealed class SaveQuotationHandler(
    IQuotationRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationCompanyLookup companyLookup,
    IQuotationProductPricingLookup pricingLookup,
    IQuotationSettingsStore settingsStore,
    ITenantPriceRounding priceRounding,
    IQuotationProductLookup productLookup,
    ShippingResolver shippingResolver,
    IQuotationWithholdingLookup withholdingLookup,
    IQuotationGeographyLookup geographyLookup,
    ITenantClock tenantClock,
    IMembershipDirectory membershipDirectory,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<SaveQuotationCommand> validator,
    ITenantModules tenantModules)
    : ICommandHandler<SaveQuotationCommand, QuotationDto>
{
    public async Task<QuotationDto> HandleAsync(
        SaveQuotationCommand command,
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

        QuotationEditable.Ensure(quotation);

        // Con guardado de estado completo, «el último que guarda gana» pisaría en silencio lo que
        // otra persona cambió después de que esta pantalla cargó — mismo motivo y mismo contrato
        // que PUT /orders/{orderId}.
        if (quotation.Version != command.ExpectedVersion)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The quotation changed after it was loaded.");
        }

        var updatedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        // El candado del cliente antes de que ApplyAsync relea lo suyo, y hasta el commit (spec 902).
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.HoldCustomerReferenceAsync(command.TenantId, quotation.ClientId, cancellationToken);
        // Una fusión confirmada entre la carga y el candado le cambia el cliente a la fila sin subir la versión: lo cargado es
        // del cliente anterior, y es el mismo 412 que si la versión hubiera cambiado.
        var stored = await repository.FindHeaderAsync(command.TenantId, quotation.Id, cancellationToken);
        if (stored?.ClientId != quotation.ClientId)
        {
            throw new RequestConcurrencyException(
                "concurrency.conflict",
                "The quotation changed after it was loaded.");
        }

        var outcome = await QuotationEditsApplication.ApplyAsync(
            quotation, command, command.TenantId, companyLookup, pricingLookup, settingsStore, priceRounding,
            shippingResolver,
            QuotationWithholdingContext.For(withholdingLookup, geographyLookup, tenantClock, command.TenantId, quotation),
            updatedBy, now, cancellationToken);
        // UpdateDetails no lo exige para que el cálculo previo, que comparte ApplyAsync, no falle
        // mientras la persona escribe. El guardado sí: nada se persiste si esto lanza. El
        // validador ya lo frena antes con el campo en `errors`; esto es el respaldo del dominio.
        quotation.EnsureBillingIdentified();
        // El total ya es el nuevo: con consumidor final de una empresa de España no pasa del tope de la factura simplificada.
        quotation.EnsureFinalConsumerWithinLimit();
        BillingPartyFiscalRules.EnsureConsistent(quotation.Billing?.ToDetails());
        await BillingPersonTypeRequirement.EnsureForQuotationAsync(
            tenantDirectory, command.TenantId, quotation, cancellationToken);

        var format = await HistoryFormat.ReadAsync(tenantDirectory, command.TenantId, cancellationToken);
        // Guardar sin cambiar el encabezado no deja fila: una lista de "editó" vacíos esconde las
        // ediciones que sí importan. El cambio de municipio de la operación y la aplicación a mano de una tasa municipal
        // van en el mismo resumen (spec ReteICA por empresa §7.8).
        string[] summaryParts =
        [
            .. new[] { QuotationChangeSummary.HeaderChanged(outcome.HeaderBefore, outcome.HeaderAfter, format) }.OfType<string>(),
            .. await QuotationMunicipalHistory.SummaryPartsAsync(geographyLookup, outcome, cancellationToken),
        ];
        if (summaryParts.Length > 0)
        {
            repository.AddHistoryEntry(QuotationHistoryEntry.Create(
                QuotationHistoryEntryId.New(),
                quotation.Id,
                QuotationHistoryEventType.Edited,
                updatedBy,
                QuotationChangeSummary.Combine(summaryParts),
                now));
        }

        // Lo descartado primero y después lo editado en el mismo cuerpo (spec §7.7).
        QuotationMunicipalHistory.RecordRateEdits(
            repository, auditPublisher, executionContext.SubjectId, command.TenantId, quotation,
            [.. outcome.Municipal.DiscardedOverrides, .. outcome.ClearedOverrides], outcome.PercentageChanges, format,
            updatedBy, now);

        auditPublisher.Publish(
            command.TenantId,
            executionContext.SubjectId,
            "quotation.quotation.updated",
            quotation.Id.ToString(),
            "success",
            now);

        await QuotationItemEditHistory.RecordAsync(
            repository, auditPublisher, productLookup, executionContext.SubjectId, command.TenantId, quotation,
            outcome.ItemEdits, format, updatedBy, now, cancellationToken);

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return quotation.ToDto();
    }
}
