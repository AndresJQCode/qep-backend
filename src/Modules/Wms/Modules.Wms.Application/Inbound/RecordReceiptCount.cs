using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inbound;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record RecordReceiptCountCommand(
    Guid TenantId,
    Guid ReceiptId,
    Guid VariantId,
    Guid? SourceLineId,
    decimal Delta,
    string? LotCode,
    DateOnly? ExpiresOn,
    string Condition,
    IReadOnlyList<Guid> PhotoFileIds,
    string? RawCode,
    string? DeviceId,
    DateTimeOffset CountedAt,
    bool UnreadableLabel,
    bool LotUnknown) : ICommand<ReceiptCountResultDto>
{
    public static RecordReceiptCountCommand From(Guid tenantId, Guid receiptId, RecordReceiptCountRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Una condición ausente cuenta como Good: es lo que un escaneo normal manda.
        return new(
            tenantId,
            receiptId,
            request.VariantId,
            request.SourceLineId,
            request.Delta,
            request.LotCode,
            request.ExpiresOn,
            string.IsNullOrWhiteSpace(request.Condition) ? nameof(ReceiptCondition.Good) : request.Condition,
            request.PhotoFileIds ?? [],
            request.RawCode,
            request.DeviceId,
            request.CountedAt,
            request.UnreadableLabel,
            request.LotUnknown);
    }
}

/// <summary>Texto libre y forma del cuerpo; las reglas que miran el perfil, los lotes y la orden las decide el handler con su código.</summary>
public sealed class RecordReceiptCountValidator : AbstractValidator<RecordReceiptCountCommand>
{
    // La columna es numeric(18,6): una cantidad mayor desbordaría en la base.
    private const decimal DeltaLimit = 1_000_000_000_000m;

    public RecordReceiptCountValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Delta)
            .Must(delta => delta != 0 && Math.Abs(delta) < DeltaLimit)
            .WithMessage("The delta cannot be zero.");
        RuleFor(command => command.Condition)
            .Must(condition => Enum.GetNames<ReceiptCondition>().Contains(condition, StringComparer.Ordinal))
            .WithMessage($"The condition must be one of: {string.Join(", ", Enum.GetNames<ReceiptCondition>())}.");
        RuleFor(command => command.RawCode)
            .Must(code => code is null || code.Trim().Length <= Incident.RawCodeMaxLength)
            .WithMessage($"The scanned code has at most {Incident.RawCodeMaxLength} characters.");
        RuleFor(command => command.DeviceId)
            .Must(device => device is null || device.Trim().Length <= WarehouseTask.DeviceIdMaxLength)
            .WithMessage($"The device id has at most {WarehouseTask.DeviceIdMaxLength} characters.");
        RuleFor(command => command.LotCode)
            .Must(code => code is null || code.Trim().Length <= Lot.CodeMaxLength)
            .WithMessage($"The lot code has at most {Lot.CodeMaxLength} characters.");
        RuleFor(command => command)
            .Must(command => !command.LotUnknown || (string.IsNullOrWhiteSpace(command.LotCode) && command.ExpiresOn is null))
            .WithName("LotUnknown")
            .WithMessage("An unknown lot excludes the lot code and the expiry date.");
        RuleFor(command => command.CountedAt).NotEmpty();
    }
}

/// <summary>
/// Un conteo por deltas (spec T3a §6.2, §12 B2, B3, I6, Q4). Ruta IK. Toma el candado <b>bloqueante</b> de la fila de la recepción
/// (nunca <c>TryLockDocumentAsync</c>: dos celulares a la vez esperan, no reciben <c>wms.document.busy</c>), relee su estado y recién
/// ahí inserta o manda el conteo a una novedad <c>LateCount</c>. Contar no sube la versión de la recepción ni mueve cantidades del
/// documento. Orden de bloqueos del conteo normal: fila de la recepción → <c>incident-seq</c>.
/// <para><b>El camino tardío</b> (recepción confirmada o descartada, documento cerrado u orden ya no recibible) toma además el candado
/// <b>bloqueante</b> del documento antes de insertar la <c>LateCount</c>, para que cerrar no pase <c>pending_incidents</c> mientras la
/// novedad se inserta. Confirmar y descartar toman documento → fila, así que el conteo no puede pedir el documento con la fila en la mano
/// (interbloqueo): al ver que es tardío suelta su transacción (no escribió nada) y empieza otra con el orden documento → fila →
/// <c>incident-seq</c>. «Tardío» no se revierte (una recepción no vuelve a <c>Counting</c>, un documento cerrado no se reabre, una orden
/// cancelada no se reconfirma), así que lo ya leído sigue siendo válido tras retomar los dos candados. El conteo normal nunca toma el
/// candado del documento: dos celulares contando no reciben <c>wms.document.busy</c>.</para>
/// </summary>
public sealed class RecordReceiptCountHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    ReceivingGate gate,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IdempotencyScope scope,
    IOperationReceipts operationReceipts,
    IClock clock,
    IReceiptRepository receipts,
    IInboundDocumentRepository documents,
    IWmsPurchaseOrderReader orders,
    IWmsCatalogReader catalog,
    IVariantProfileRepository profiles,
    ILotRepository lots,
    TaskIncidentRecorder evidenceRecorder,
    ReceivingIncidents incidents,
    IValidator<RecordReceiptCountCommand> validator)
    : ICommandHandler<RecordReceiptCountCommand, ReceiptCountResultDto>
{
    public async Task<ReceiptCountResultDto> HandleAsync(RecordReceiptCountCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.ReceiptPerform, ct: cancellationToken);
        await gate.EnsureEnabledAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var key = scope.Key ?? throw new InvalidOperationException("Counting a receipt must run behind the idempotency key.");
        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var condition = Enum.Parse<ReceiptCondition>(command.Condition);

        var attempt = await TryCountAsync(command, condition, member, key, cancellationToken);
        if (attempt.Result is { } counted)
        {
            return counted;
        }

        var (late, evidence) = (attempt.Late!, attempt.Evidence);
        await using var lateTransaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockDocumentAsync(late.Document.Id, cancellationToken);
        if (!await receipts.LockAsync(command.TenantId, command.ReceiptId, cancellationToken))
        {
            throw WmsNotFound.Receipt(command.ReceiptId);
        }

        return await RecordLateAsync(
            command, late.Document, late.Receipt, condition, evidence, member, key, clock.UtcNow, cancellationToken);
    }

    private sealed record LateCountContext(InboundDocument Document, Receipt Receipt);

    /// <param name="Result">El conteo ya registrado, o <c>null</c> si es tardío: entonces <paramref name="Late"/> trae lo leído.</param>
    private sealed record CountAttempt(
        ReceiptCountResultDto? Result, LateCountContext? Late, IReadOnlyList<IncidentEvidence> Evidence);

    // El conteo normal, bajo la fila de la recepción. Un conteo tardío no se escribe acá: se devuelve sin guardar (la transacción se
    // deshace al salir) para que el llamador retome los candados en el orden documento → fila.
    private async Task<CountAttempt> TryCountAsync(
        RecordReceiptCountCommand command, ReceiptCondition condition, Guid member, string key, CancellationToken cancellationToken)
    {
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        if (!await receipts.LockAsync(command.TenantId, command.ReceiptId, cancellationToken))
        {
            throw WmsNotFound.Receipt(command.ReceiptId);
        }

        // Después del candado: el estado que se ve es el que dejó quien confirmó o descartó antes.
        var receipt = await receipts.GetAsync(command.TenantId, command.ReceiptId, cancellationToken)
            ?? throw WmsNotFound.Receipt(command.ReceiptId);
        var document = await documents.GetAsync(command.TenantId, receipt.InboundDocumentId, cancellationToken)
            ?? throw WmsNotFound.InboundDocument(receipt.InboundDocumentId);
        await authorization.EnsureAsync(
            executionContext, command.TenantId, WmsPermissions.ReceiptPerform, document.OwnerId, document.WarehouseId, cancellationToken);

        var now = clock.UtcNow;
        var order = await orders.GetAsync(command.TenantId, document.SourceId, cancellationToken);
        var late = receipt.Status != ReceiptStatus.Counting
            || document.Status != InboundDocumentStatus.Open
            || order is not { Status: WmsPurchaseOrderStatus.Confirmed };

        var evidence = await evidenceRecorder.ResolveEvidenceAsync(command.TenantId, command.PhotoFileIds, cancellationToken);
        if (command.PhotoFileIds.Count > 0 && condition != ReceiptCondition.Damaged)
        {
            throw new WmsDomainException(
                WmsErrorCodes.IncidentEvidenceInvalid, "Las fotos sólo acompañan a un conteo dañado.");
        }

        if (late)
        {
            return new CountAttempt(null, new LateCountContext(document, receipt), evidence);
        }

        await ValidateAsync(command, document, cancellationToken);
        if (command.SourceLineId is { } named && document.Lines.SingleOrDefault(line => line.SourceLineId == named) is { VariantId: null })
        {
            throw new WmsDomainException(WmsErrorCodes.InboundLineWithoutVariant, "Esa línea de la orden no tiene producto: no se puede contar.");
        }

        var (lineId, problem) = ReceivingLines.Resolve(document, command.VariantId, command.SourceLineId);
        if (problem is not null)
        {
            throw new ValidationException([new ValidationFailure("sourceLineId", problem)]);
        }

        var input = new ReceiptCountInput(
            command.VariantId,
            lineId,
            command.Delta,
            command.LotUnknown ? null : command.LotCode,
            command.LotUnknown ? null : command.ExpiresOn,
            condition,
            command.LotUnknown,
            command.PhotoFileIds,
            command.RawCode,
            command.DeviceId,
            command.CountedAt);
        var count = ReceiptCount.Record(command.TenantId, receipt.Id, input, member, key);

        // La regla de suma no negativa se revisa bajo el candado de la recepción.
        var existing = await receipts.ListCountsAsync(command.TenantId, receipt.Id, cancellationToken);
        ReceiptTally.EnsureNotNegative(existing.Select(item => item.ToCounted()), count.ToCounted());
        receipts.AddCount(count);
        var keyTotal = existing.Where(item => item.Key == count.Key).Sum(item => item.Delta) + count.Delta;

        Guid? unreadableId = null;
        if (command.UnreadableLabel)
        {
            var subject = new IncidentSubject(null, null, null, command.VariantId, null, null, null, Math.Abs(command.Delta), InboundSourceLineId: lineId);
            var incident = await incidents.ReportAsync(
                document,
                receipt.Id,
                IncidentType.UnreadableLabel,
                subject,
                "El operario eligió la variante a mano: la etiqueta no se podía leer.",
                null,
                [],
                member,
                command.DeviceId,
                null,
                now,
                cancellationToken,
                command.RawCode);
            unreadableId = incident.Id;
        }

        var dto = new ReceiptCountResultDto(count.Id, null, unreadableId, keyTotal);
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new CountAttempt(dto, null, evidence);
    }

    // Spec §6.2 y §12 B3: el conteo llegó con la recepción cerrada, descartada o la orden ya no recibible. Se guarda aparte, en una
    // novedad, y responde 200: el celular sin señal no debe reintentar para siempre.
    private async Task<ReceiptCountResultDto> RecordLateAsync(
        RecordReceiptCountCommand command,
        InboundDocument document,
        Receipt receipt,
        ReceiptCondition condition,
        IReadOnlyList<IncidentEvidence> evidence,
        Guid member,
        string key,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var (lineId, _) = ReceivingLines.Resolve(document, command.VariantId, command.SourceLineId is { } named
            && document.Lines.Any(line => line.SourceLineId == named) ? command.SourceLineId : null);
        var payload = new ReceivingCountPayload(
            command.VariantId,
            lineId,
            command.Delta,
            command.LotUnknown ? null : command.LotCode?.Trim(),
            command.LotUnknown ? null : command.ExpiresOn,
            condition.ToString(),
            command.LotUnknown,
            command.PhotoFileIds,
            command.CountedAt.ToUniversalTime(),
            member);
        var subject = new IncidentSubject(
            null, null, null, command.VariantId, null, null, null, Math.Abs(command.Delta), InboundSourceLineId: lineId);
        var incident = await incidents.ReportAsync(
            document,
            receipt.Id,
            IncidentType.LateCount,
            subject,
            "El conteo llegó cuando la recepción ya estaba cerrada: lo decide el supervisor.",
            payload.ToJson(),
            evidence,
            member,
            command.DeviceId,
            key,
            now,
            cancellationToken,
            command.RawCode);
        var dto = new ReceiptCountResultDto(null, incident.Id, null, 0m);
        operationReceipts.Record(dto);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return dto;
    }

    // Las reglas de spec §6.2 en el orden del plan: variante conocida y física, seguimiento, lote y vencimiento, vencimiento de un lote
    // existente y decimales de la unidad base.
    private async Task ValidateAsync(
        RecordReceiptCountCommand command, InboundDocument document, CancellationToken cancellationToken)
    {
        var snapshot = (await catalog.GetVariantsAsync(command.TenantId, [command.VariantId], cancellationToken)).SingleOrDefault()
            ?? throw new WmsDomainException(WmsErrorCodes.ProfileVariantUnknown, $"Variant '{command.VariantId}' is not known to the catalog.");
        if (snapshot.Kind != BuildingBlocks.Domain.Catalog.ProductKind.Physical)
        {
            throw new WmsDomainException(WmsErrorCodes.InboundNotPhysical, "Un servicio no se recibe: no es un producto físico.");
        }

        var profile = await profiles.GetOrCreateDefaultAsync(command.TenantId, command.VariantId, cancellationToken);
        if (profile.Tracking == TrackingPolicy.Serial)
        {
            throw new WmsDomainException(
                WmsErrorCodes.SerialRequired, "Este producto se controla por serie y todavía no se puede recibir con el WMS.");
        }

        var lotCode = string.IsNullOrWhiteSpace(command.LotCode) ? null : command.LotCode.Trim();
        if (profile.Tracking == TrackingPolicy.Lot && !command.LotUnknown)
        {
            if (lotCode is null)
            {
                throw new WmsDomainException(WmsErrorCodes.LotRequired, "Este producto se controla por lote: indica el lote.");
            }

            // Sólo un producto por lote guarda su vencimiento en el lote (un lote es lo que lo lleva).
            if (profile.TracksExpiry && command.ExpiresOn is null)
            {
                throw new WmsDomainException(WmsErrorCodes.LotExpiryRequired, "Este producto controla vencimiento: indica la fecha de vencimiento.");
            }
        }

        if (profile.Tracking == TrackingPolicy.None && (lotCode is not null || command.ExpiresOn is not null || command.LotUnknown))
        {
            throw new WmsDomainException(WmsErrorCodes.LotNotAllowed, "Este producto no se controla por lote.");
        }

        if (lotCode is not null)
        {
            var existing = await lots.FindAsync(command.TenantId, document.OwnerId, command.VariantId, lotCode, cancellationToken);
            if (existing is not null && existing.ExpirationDate != command.ExpiresOn)
            {
                throw new WmsDomainException(
                    WmsErrorCodes.LotExpiryMismatch, "El lote ya existe con otra fecha de vencimiento.");
            }
        }

        var amount = Math.Abs(command.Delta);
        if (decimal.Round(amount, profile.BaseUomPrecision) != amount)
        {
            throw new WmsDomainException(
                WmsErrorCodes.UomPrecisionExceeded,
                $"La cantidad admite como máximo {profile.BaseUomPrecision} decimales para esta variante.");
        }
    }
}
