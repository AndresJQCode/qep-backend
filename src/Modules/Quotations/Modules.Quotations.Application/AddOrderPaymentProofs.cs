using BuildingBlocks.Application;
using FluentValidation;
using Modules.Quotations.Domain;
using Modules.Tenancy.Application;

namespace Modules.Quotations.Application;

/// <summary>
/// Sumar comprobantes a un pedido que ya existe, y corregir el monto de los que ya tenía
/// cargados (a pedido, 2026-09). El estado de pago no viaja: lo calcula el sistema con los
/// comprobantes y nunca deja el pedido pagado (spec 2026-11-10 §3.2). Ruta hermana de
/// <see cref="CancelOrderCommand"/>: un único gesto puntual —"cargué o corregí lo que hacía
/// falta"— para destrabar el cobro cuando el pago no había quedado completo o correcto.
/// </summary>
public sealed record AddOrderPaymentProofsCommand(
    Guid TenantId,
    Guid OrderId,
    string? Notes,
    IReadOnlyCollection<OrderPaymentProofRequest> PaymentProofs,
    IReadOnlyCollection<OrderPaymentProofUpdateRequest> UpdatedProofs) : ICommand<OrderDto>;

public sealed class AddOrderPaymentProofsValidator
    : AbstractValidator<AddOrderPaymentProofsCommand>
{
    public AddOrderPaymentProofsValidator()
    {
        RuleFor(command => command.Notes).IsStorableNote();
        RuleForEach(command => command.PaymentProofs)
            .NotNull()
            .WithMessage(OrderRequestRules.EmptyProofMessage)
            .SetValidator(new OrderPaymentProofRequestValidator());
        RuleForEach(command => command.UpdatedProofs)
            .NotNull()
            .WithMessage(OrderRequestRules.EmptyProofMessage)
            .SetValidator(new OrderPaymentProofUpdateRequestValidator());

        // Revisión final (I2): un archivo, un adjunto (D16). El mismo archivo dos veces en un request
        // —como comprobante nuevo, como reemplazo o como los dos— tendría dos copias públicas con claves
        // distintas y Storage sólo registra una: la otra quedaría expuesta. Y corregir dos veces el mismo
        // comprobante no tiene un resultado único.
        RuleFor(command => command.PaymentProofs)
            .Must((command, _) => !OrderRequestRules.HasDuplicates(command.PaymentProofs
                .Where(proof => proof is not null)
                .Select(proof => proof.FileId)
                .Concat(command.UpdatedProofs
                    .Where(update => update?.NewFileId is not null)
                    .Select(update => update.NewFileId!.Value))))
            .WithMessage("The same file cannot be attached more than once in a request.")
            .When(command => command.PaymentProofs is not null && command.UpdatedProofs is not null);
        RuleFor(command => command.UpdatedProofs)
            .Must(updates => !OrderRequestRules.HasDuplicates(
                updates.Where(update => update is not null).Select(update => update.ProofId)))
            .WithMessage("The same payment proof cannot be updated more than once in a request.")
            .When(command => command.UpdatedProofs is not null);
    }
}

internal sealed class OrderPaymentProofUpdateRequestValidator
    : AbstractValidator<OrderPaymentProofUpdateRequest>
{
    public OrderPaymentProofUpdateRequestValidator()
    {
        RuleFor(request => request.ProofId).NotEmpty();
        RuleFor(request => request.Amount).IsPaymentProofAmount();
        RuleFor(request => request.NewFileId)
            .NotEqual(Guid.Empty)
            .When(request => request.NewFileId is not null);
    }
}

public sealed class AddOrderPaymentProofsHandler(
    IOrderRepository repository,
    IQuotationsUnitOfWork unitOfWork,
    IQuotationAuditPublisher auditPublisher,
    IQuotationFileLookup fileLookup,
    IPaymentProofPublisher paymentProofPublisher,
    IOrderPaymentProofEventPublisher paymentProofEvents,
    IMembershipDirectory membershipDirectory,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    IClock clock,
    IValidator<AddOrderPaymentProofsCommand> validator)
    : ICommandHandler<AddOrderPaymentProofsCommand, OrderDto>
{
    public async Task<OrderDto> HandleAsync(
        AddOrderPaymentProofsCommand command,
        CancellationToken cancellationToken)
    {
        QuotationsAuthorization.EnsureAuthorized(
            executionContext, command.TenantId, OrdersPermissions.OrderManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // Por el id del pedido: los comprobantes son suyos, no de la cotización.
        var order = await repository.FindByIdAsync(
            command.TenantId, new OrderId(command.OrderId), cancellationToken)
            ?? throw OrderNotFound.ById(command.OrderId);
        PaidOrderProofRemoval.EnsureAmountCorrectionAuthorized(
            executionContext,
            command.TenantId,
            order,
            command.UpdatedProofs.Select(update => (update.ProofId, update.Amount)));

        // Los comprobantes nuevos en dos lecturas, no dos por comprobante. Los reemplazos siguen de a uno: cada uno
        // excluye su propio comprobante de la pregunta de uso, y el lote sólo admite una exclusión.
        await OrderPaymentProofResolver.ResolveManyAsync(
            fileLookup,
            repository,
            command.TenantId,
            command.PaymentProofs.Select(proof => proof.FileId).ToArray(),
            exceptProofId: null,
            cancellationToken);

        foreach (var update in command.UpdatedProofs)
        {
            if (update.NewFileId is { } newFileId)
            {
                await OrderPaymentProofResolver.ResolveAsync(
                    fileLookup,
                    repository,
                    command.TenantId,
                    newFileId,
                    new OrderPaymentProofId(update.ProofId),
                    cancellationToken);
            }
        }

        var uploadedBy = await QuotationAdvisorResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);

        var format = await HistoryFormat.ReadAsync(tenantDirectory, command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        // Sólo se publica lo que de verdad cambia de archivo: un comprobante nuevo siempre, y uno
        // que se reemplaza (a pedido, 2026-09-15) — corregir sólo el monto no toca el archivo.
        // Antes del dominio y con rollback, igual que al convertir (P7): si otra persona acaba de
        // congelar el pedido, AddPaymentProofs lo rechaza con order.order.not_editable después de
        // copiar, y esas copias se borran.
        var copies = new PaymentProofCopies(paymentProofPublisher);
        // D19 (spec 2026-09-16): el archivo y la clave de cada comprobante que se reemplaza, capturados
        // ANTES de mutar el agregado, porque UpdateFile los pisa. Quotations ya no borra la copia vieja
        // después de guardar: la borra Storage al consumir el evento, junto con el archivo, y reintenta
        // si falla. Un ProofId que no es de este pedido no aporta nada acá: AddPaymentProofs lo rechaza.
        var replacedFiles = command.UpdatedProofs
            .Where(update => update.NewFileId is not null)
            .Select(update => order.PaymentProofs
                .FirstOrDefault(proof => proof.Id.Value == update.ProofId))
            .OfType<OrderPaymentProof>()
            .Select(proof => new DetachedPaymentProof(proof.FileId, proof.PublicStorageKey))
            .ToArray();

        try
        {
            var proofs = await copies.PublishAsync(
                command.TenantId, command.PaymentProofs, cancellationToken);

            var updatedProofs = new List<OrderPaymentProofAmountUpdate>(command.UpdatedProofs.Count);
            foreach (var update in command.UpdatedProofs)
            {
                string? newPublicStorageKey = null;
                if (update.NewFileId is { } newFileId)
                {
                    newPublicStorageKey = await copies.PublishReplacementAsync(
                        command.TenantId, newFileId, cancellationToken);
                }

                updatedProofs.Add(new OrderPaymentProofAmountUpdate(
                    new OrderPaymentProofId(update.ProofId), update.Amount, update.NewFileId,
                    newPublicStorageKey, update.PaidOn));
            }

            var paymentChange = order.AddPaymentProofs(
                proofs,
                command.Notes,
                uploadedBy,
                now,
                updatedProofs);
            if (paymentChange is not null)
            {
                repository.AddHistoryEntry(OrderHistoryEntry.Create(
                    OrderHistoryEntryId.New(), order.Id, OrderHistoryEventType.PaymentStatusRecalculated, uploadedBy,
                    OrderChangeSummary.PaymentStatusRecalculated(paymentChange, format), now));
            }

            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                "quotation.order.payment_proofs_added",
                order.Id.ToString(),
                "success",
                now);
            // D9 y D19 (spec 2026-09-16): los comprobantes nuevos y los archivos de reemplazo; corregir
            // sólo un monto no mueve nada.
            var attached = PaymentProofCopies.AttachedFrom(proofs)
                .Concat(PaymentProofCopies.AttachedFromReplacements(updatedProofs))
                .ToArray();
            if (attached.Length > 0)
            {
                paymentProofEvents.PublishAttached(command.TenantId, order.Id, attached, now);
            }

            // D19: en la misma transacción, lo que el pedido dejó de usar. Storage borra la copia de cada
            // adjunto soltado y, si el archivo es un PaymentProof que nadie retiene, el archivo —del
            // bucket público si ya se movió, de staging/ si no— y lo marca purgado. Sale también con la
            // opción apagada: un PaymentProof sin copia igual tiene su temporal. Reemplazar por el mismo
            // archivo también suelta la clave vieja: la copia nueva tiene otra (ver DetachedFrom).
            var detached = PaymentProofCopies.DetachedFrom(
                replacedFiles,
                order.PaymentProofs.Select(proof => new DetachedPaymentProof(proof.FileId, proof.PublicStorageKey)));
            if (detached.Length > 0)
            {
                paymentProofEvents.PublishDetached(command.TenantId, order.Id, detached, now);
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await copies.RollbackAsync();
            throw;
        }

        return order.ToDto();
    }
}
