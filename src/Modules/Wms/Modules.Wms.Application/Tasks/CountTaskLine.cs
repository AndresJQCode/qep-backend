using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;

namespace Modules.Wms.Application;

public sealed record CountTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    Guid LocationId,
    Guid? LotId,
    decimal QuantityCounted,
    DateTimeOffset? OccurredAt,
    string DeviceId,
    string? LotCode = null) : ICommand<TaskDto>
{
    public static CountTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, CountTaskLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId,
            taskId,
            lineId,
            request.LeaseToken,
            request.LocationId,
            request.LotId,
            request.QuantityCounted,
            request.OccurredAt,
            request.DeviceId ?? string.Empty,
            // Recortado aquí: la novedad SyncConflict guarda el comando entero, y no debe pasar de lo que mide el validador.
            request.LotCode?.Trim());
    }
}

/// <summary>La ventana y el piso de <c>OccurredAt</c> no se miran aquí: los aplican la tarea y el ledger, con el código del ledger.</summary>
public sealed class CountTaskLineValidator : AbstractValidator<CountTaskLineCommand>
{
    public CountTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.QuantityCounted).GreaterThanOrEqualTo(0m).FitsQuantityColumn();
        RuleFor(command => command.OccurredAt).NotNull();
        RuleFor(command => command.LotCode)
            .Must(code => code is null || code.Trim().Length <= Lot.CodeMaxLength)
            .WithMessage($"El código del lote tiene a lo sumo {Lot.CodeMaxLength} caracteres.");
        // PostgreSQL no admite el carácter nulo en text ni en jsonb: sin esto saldría como 500.
        RuleFor(command => command.LotCode)
            .Must(code => code is null || !code.Contains('\0', StringComparison.Ordinal))
            .WithMessage("El código del lote tiene un carácter no válido.");
        RuleFor(command => command.LotCode)
            .Must((command, code) => command.LotId is null || string.IsNullOrWhiteSpace(code))
            .WithMessage("Manda el lote o su código, no los dos.");
    }
}

/// <summary>
/// El operario cuenta lo que hay en la ubicación de la línea de un <c>Count</c> (spec 2026-11-26 §6.2 y §8.4, DA-40). Es a ciegas: el
/// servidor nunca le dice lo esperado. Cerrar la línea cierra la tarea, y <see cref="CountVerificationHook"/> (dentro de esta misma
/// transacción) compara lo contado con el saldo y resuelve las novedades o propone el ajuste. No escribe al ledger y <b>no toma el
/// <c>count-key</c></b>: ya tiene la fila del <c>Count</c>, y tomarlo después invertiría el orden de bloqueos de <c>short</c>. Ruta IK.
/// </summary>
public sealed class CountTaskLineHandler(
    OperatorLineRunner runner,
    IVariantProfileRepository profiles,
    ILotRepository lots,
    IIncidentRepository incidents,
    IStockReadQueries stock,
    IValidator<CountTaskLineCommand> validator)
    : ICommandHandler<CountTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(CountTaskLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await runner.AuthorizeAsync(command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var occurredAt = command.OccurredAt!.Value;

        return await runner.RunAsync(
            new OperatorLineRequest(
                command.TenantId,
                command.TaskId,
                command.LineId,
                command.LeaseToken,
                command.DeviceId,
                occurredAt,
                "count",
                command,
                command.QuantityCounted),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        CountTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);

        // Antes que cualquier otra comprobación: contar una línea de movimiento es una transición inválida, no un error de lote.
        if (!TaskTypePolicy.ConfirmsByCount(task.Type))
        {
            throw new TaskTransitionException(task.Status.ToString(), "count-line");
        }

        // Decisión 33, defensa en profundidad: aunque el Count llegara a sus manos (lo tenía en curso antes de reportar), quien reportó
        // la novedad que verifica no lo cuenta.
        await CountSelfVerificationRule.EnsureNotReporterAsync(incidents, command.TenantId, task, member, cancellationToken);

        if (command.LocationId != line.FromLocationId.Value)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLocationMismatch, "La ubicación escaneada no es la de la línea.");
        }

        var profile = await profiles.FindAsync(command.TenantId, line.RequireVariant(), cancellationToken);

        // Un Count de una variante de series no se genera (DA-44); esto atrapa un cambio de control posterior a la generación:
        // no se registra nada y el supervisor cancela la tarea.
        if (profile?.Tracking == TrackingPolicy.Serial)
        {
            throw new WmsDomainException(
                WmsErrorCodes.SerialRequired, "Esta variante se controla por series: no se cuenta por cantidad, el supervisor la resuelve.");
        }

        // El código escaneado se resuelve a su id y sigue el mismo camino que un lotId. Un código que no existe nunca se trata como
        // «sin lote»: con 0 cerraría la línea escondiendo lo que el operario sí escaneó. El detalle no dice qué lotes hay (es a ciegas).
        var code = string.IsNullOrWhiteSpace(command.LotCode) ? null : command.LotCode;
        var scanned = code is null
            ? command.LotId
            : await TaskLotRules.FindByCodeAsync(
                lots, command.TenantId, task.OwnerId.Value, line.RequireVariant(), code, cancellationToken);
        if (code is not null && scanned is null && line.LotId is null)
        {
            throw new WmsDomainException(
                WmsErrorCodes.LotNotFound, "Ese código de lote no existe para este producto. Revisa la etiqueta y vuelve a escanear.");
        }

        // Con lote fijo, un código que no existe tampoco es el de la línea.
        if (line.LotId is { } fixedLot && (code is not null || scanned is not null) && scanned != fixedLot.Value)
        {
            throw new WmsDomainException(WmsErrorCodes.TaskLotMismatch, "El lote escaneado no es el de la línea.");
        }

        var lot = line.LotId?.Value ?? scanned;

        // Sin lote no hay saldo que comparar, y se propondría un ajuste que el ledger rechazaría al contabilizar. La excepción es un cero
        // donde el sistema no tiene nada del producto (la tarea de un no esperado): se compara cero con cero y no se propone nada. Con
        // existencias de algún lote aceptarlo diría «sin diferencia» y escondería el faltante.
        if (lot is null
            && profile?.Tracking == TrackingPolicy.Lot
            && !(command.QuantityCounted == 0m
                && await BlindCountOnHand.HasNoneAsync(
                    stock, command.TenantId, task.OwnerId.Value, line.FromLocationId.Value, line.RequireVariant(), cancellationToken)))
        {
            throw new WmsDomainException(WmsErrorCodes.LotRequired, "Esta variante se controla por lote: escanea el lote que contaste.");
        }

        // Sólo el id que vino en el cuerpo: el resuelto por código ya es de este dueño y variante.
        if (line.LotId is null && command.LotId is { } sentLot)
        {
            await TaskLotRules.EnsureLotAsync(
                lots, command.TenantId, task.OwnerId.Value, line.RequireVariant(), sentLot, cancellationToken);
        }

        task.RecordCount(
            member,
            command.LeaseToken,
            command.DeviceId,
            line.Id,
            command.QuantityCounted,
            lot is { } lotId ? new LotId(lotId) : null,
            context.Now,
            occurredAt,
            context.MemberIsBusy);
    }
}
