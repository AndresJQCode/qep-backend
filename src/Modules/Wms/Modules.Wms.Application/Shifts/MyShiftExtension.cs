using BuildingBlocks.Application;
using FluentValidation;
using Modules.Tenancy.Application;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Availability;
using Modules.Wms.Domain.Inbound;

namespace Modules.Wms.Application;

/// <summary>Cuerpo de <c>POST /me/shift/extensions</c> (spec 2026-12-01 §7.4): el <c>endsAt</c> que la app mostró en el aviso. Sin
/// <c>version</c>: si otro celular ya extendió, el fin no coincide y la respuesta es 200 sin cambios (idempotente por valor).</summary>
public sealed record ExtendMyShiftRequest(DateTimeOffset? EndsAt, string? DeviceId);

public sealed record ExtendMyShiftCommand(Guid TenantId, DateTimeOffset? EndsAt, string DeviceId) : ICommand<MyAvailabilityDto>
{
    public static ExtendMyShiftCommand From(Guid tenantId, ExtendMyShiftRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(tenantId, request.EndsAt, request.DeviceId ?? string.Empty);
    }
}

/// <summary>Spec §7.4: <c>errors</c> con <c>endsAt</c> (falta) y <c>deviceId</c> (<c>MustBeADeviceId</c>).</summary>
public sealed class ExtendMyShiftValidator : AbstractValidator<ExtendMyShiftCommand>
{
    public ExtendMyShiftValidator()
    {
        RuleFor(command => command.EndsAt)
            .NotNull()
            .OverridePropertyName("endsAt")
            .WithMessage("Indica el fin de turno que te mostró el aviso.");

        RuleFor(command => command.DeviceId)
            .MustBeADeviceId()
            .OverridePropertyName("deviceId");
    }
}

/// <summary>
/// <c>POST /me/shift/extensions</c> (spec 2026-12-01 §7.4, D-1): «Seguir trabajando». Política <c>wms.document.read</c> y, como el
/// <c>PUT /me/availability</c>, algún permiso de tipo de tarea (si no, 403). Toma <c>task-member:{id}</c> → fila de disponibilidad → turno
/// abierto (el orden de <c>wms.md</c>, el mismo del cierre automático: si el cierre gana el candado, esto responde
/// <c>wms.shift.not_open</c>; si gana esto, el cierre revalida y ya no está vencido). <see cref="Domain.Shifts.OperatorShift.Extend"/> decide:
/// fuera de turno o pasado el cierre 422 <c>wms.shift.not_open</c>, antes de <c>warnAt</c> 422 <c>wms.shift.extension_not_due</c>, un
/// <c>endsAt</c> viejo 200 sin cambios. Al extender guarda la extensión (la traza: sin auditoría aparte) y sube la versión de la disponibilidad
/// (<see cref="OperatorAvailability.TouchShift"/>), así <c>WmsUnitOfWork</c> avisa a los otros dispositivos y al tablero tras el commit.
/// </summary>
public sealed class ExtendMyShiftHandler(
    IExecutionContext executionContext,
    WmsAuthorization authorization,
    WmsCaller caller,
    IWmsUnitOfWork unitOfWork,
    IOperatorAvailabilityRepository availability,
    IOperatorShiftRepository shifts,
    IWmsSettingsRepository settings,
    MyAvailabilityComposer composer,
    IClock clock,
    IValidator<ExtendMyShiftCommand> validator)
    : ICommandHandler<ExtendMyShiftCommand, MyAvailabilityDto>
{
    public async Task<MyAvailabilityDto> HandleAsync(ExtendMyShiftCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await authorization.EnsureAsync(executionContext, command.TenantId, WmsPermissions.DocumentRead, ct: cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        if (TaskTypePermissions.AllowedFor(executionContext).Count == 0)
        {
            throw WmsAuthorization.Denied();
        }

        var member = await caller.RequireAsync(command.TenantId, cancellationToken);
        var now = clock.UtcNow;

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockAsync(TaskMemberLocks.For(member), cancellationToken);
        var row = await availability.LockForUpdateAsync(command.TenantId, member, cancellationToken);
        var shift = row is null || row.State == OperatorAvailabilityState.OffShift
            ? null
            : await shifts.LockOpenAsync(command.TenantId, member, cancellationToken);
        if (row is null || shift is null)
        {
            // Fuera de turno, sin fila, o un turno de antes de la tarjeta de turnos sin registro: no hay turno que extender.
            throw new WmsDomainException(WmsErrorCodes.ShiftNotOpen, "No tienes un turno abierto para extender.");
        }

        var grace = (await settings.FindAsync(command.TenantId, cancellationToken))?.ShiftGraceMinutes ?? WmsSettings.DefaultShiftGraceMinutes;
        if (shift.Extend(command.EndsAt!.Value, command.DeviceId, now, grace) is { } extension)
        {
            shifts.AddExtension(extension);
            row.TouchShift();
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await composer.ComposeAsync(row, now, cancellationToken);
    }
}
