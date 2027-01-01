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
    bool LotUnknown,
    Guid? HandlingUnitId = null,
    string? Serial = null) : ICommand<ReceiptCountResultDto>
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
            request.LotUnknown,
            request.HandlingUnitId,
            string.IsNullOrEmpty(request.Serial) ? request.Serial : request.Serial.Trim());
    }
}

/// <summary>Texto libre y forma del cuerpo; las reglas que miran el perfil, los lotes y la orden las decide el handler con su código.</summary>
public sealed class RecordReceiptCountValidator : AbstractValidator<RecordReceiptCountCommand>
{
    public RecordReceiptCountValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Delta)
            .NotEqual(0m).WithMessage("The delta cannot be zero.")
            .FitsQuantityColumn();
        RuleFor(command => command.Condition)
            .Must(condition => Enum.GetNames<ReceiptCondition>().Contains(condition, StringComparer.Ordinal))
            .WithMessage($"The condition must be one of: {string.Join(", ", Enum.GetNames<ReceiptCondition>())}.");
        RuleFor(command => command.RawCode)
            .Must(code => code is null || code.Trim().Length <= Incident.RawCodeMaxLength)
            .WithMessage($"The scanned code has at most {Incident.RawCodeMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("El código escaneado tiene un carácter no válido.");
        RuleFor(command => command.DeviceId)
            .Must(device => device is null || device.Trim().Length <= WarehouseTask.DeviceIdMaxLength)
            .WithMessage($"The device id has at most {WarehouseTask.DeviceIdMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("El identificador del dispositivo tiene un carácter no válido.");
        RuleFor(command => command.LotCode)
            .Must(code => code is null || code.Trim().Length <= Lot.CodeMaxLength)
            .WithMessage($"The lot code has at most {Lot.CodeMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("El código del lote tiene un carácter no válido.");
        RuleFor(command => command)
            .Must(command => !command.LotUnknown || (string.IsNullOrWhiteSpace(command.LotCode) && command.ExpiresOn is null))
            .WithName("LotUnknown")
            .WithMessage("An unknown lot excludes the lot code and the expiry date.");
        RuleFor(command => command.CountedAt).NotEmpty();
        // Spec serie §5.5: una serie vacía o más larga que la columna es del campo, no del dominio.
        RuleFor(command => command.Serial)
            .Must(serial => serial is null || (serial.Length > 0 && serial.Length <= SerialUnit.MaxLength))
            .WithMessage($"The serial is not empty and has at most {SerialUnit.MaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("La serie tiene un carácter no válido.");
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
    ReceivingCountRules rules,
    TaskIncidentRecorder evidenceRecorder,
    ReceivingIncidents incidents,
    IHandlingUnitRepository units,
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

        // T3b §5.2: la placa es de esta recepción; mientras cuenta, además, se está armando. Un conteo tardío la nombra igual y su
        // novedad la guarda (§6.6): la placa ya pudo cerrarse, así que ahí sólo se exige que sea de la recepción.
        await EnsureHandlingUnitAsync(command, condition, receipt.Id, requireBuilding: !late, cancellationToken);

        if (late)
        {
            return new CountAttempt(null, new LateCountContext(document, receipt), evidence);
        }

        await rules.EnsureValidAsync(
            command.TenantId, document.OwnerId, command.VariantId, command.Delta, command.LotCode, command.ExpiresOn, command.LotUnknown,
            cancellationToken,
            command.Serial);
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
            command.CountedAt,
            command.HandlingUnitId,
            command.Serial);
        var count = ReceiptCount.Record(command.TenantId, receipt.Id, input, member, key);

        // La regla de suma no negativa se revisa bajo el candado de la recepción.
        var existing = await receipts.ListCountsAsync(command.TenantId, receipt.Id, cancellationToken);
        ReceiptTally.EnsureNotNegative(existing.Select(item => item.ToCounted()), count.ToCounted());
        EnsureSerialCountedOnce(existing, count);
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
            member,
            command.HandlingUnitId,
            command.Serial);
        var subject = new IncidentSubject(
            null,
            null,
            null,
            command.VariantId,
            null,
            null,
            null,
            Math.Abs(command.Delta),
            InboundSourceLineId: lineId,
            HandlingUnitId: command.HandlingUnitId);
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

    // T3b §5.4: por recepción, una (variante, serie) suma 0 o 1, en cualquier clave. Contarla otra vez es duplicada; deshacer una que no está
    // contada, negativa. Bajo el candado de la recepción, como la suma por clave.
    private static void EnsureSerialCountedOnce(IReadOnlyList<ReceiptCount> existing, ReceiptCount count)
    {
        if (count.Serial is not { } serial)
        {
            return;
        }

        var total = existing
            .Where(item => item.VariantId == count.VariantId && string.Equals(item.Serial, serial, StringComparison.Ordinal))
            .Sum(item => item.Delta) + count.Delta;
        if (total > 1m)
        {
            throw new SerialException(WmsErrorCodes.ReceiptSerialDuplicate, "Esa serie ya está contada en esta recepción.", [serial]);
        }

        if (total < 0m)
        {
            throw new WmsDomainException(WmsErrorCodes.ReceiptCountNegative, "Esa serie no está contada: no hay nada que deshacer.");
        }
    }

    // T3b §5.2 y D-3. Lo dañado se aparta: no entra en una placa. Una placa que no existe en el tenant, que no salió de esta recepción o
    // (contando) que ya no se está armando es inválida, sin decir cuál de las tres: la del otro tenant no se confirma.
    private async Task EnsureHandlingUnitAsync(
        RecordReceiptCountCommand command, ReceiptCondition condition, Guid receiptId, bool requireBuilding, CancellationToken cancellationToken)
    {
        if (command.HandlingUnitId is not { } unitId)
        {
            return;
        }

        if (condition == ReceiptCondition.Damaged)
        {
            throw new WmsDomainException(
                WmsErrorCodes.ReceiptHandlingUnitDamaged, "Lo dañado se aparta: no se cuenta dentro de una caja o un palet.");
        }

        var unit = await units.FindAsync(command.TenantId, unitId, cancellationToken);
        if (unit is null
            || unit.SourceType != HandlingUnitSources.Receipt
            || unit.SourceId != receiptId
            || (requireBuilding && unit.Status != HandlingUnitStatus.Building))
        {
            throw new WmsDomainException(
                WmsErrorCodes.ReceiptHandlingUnitInvalid, "Esa caja o palet no es de esta recepción.");
        }
    }
}
