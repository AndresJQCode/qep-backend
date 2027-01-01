using BuildingBlocks.Application;
using FluentValidation;
using Modules.Wms.Domain;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.Application;

public sealed record LocationFullTaskLineCommand(
    Guid TenantId,
    Guid TaskId,
    Guid LineId,
    Guid LeaseToken,
    Guid LocationId,
    string? Note,
    IReadOnlyList<Guid>? PhotoFileIds,
    DateTimeOffset? OccurredAt,
    string DeviceId) : ICommand<TaskDto>
{
    public static LocationFullTaskLineCommand From(Guid tenantId, Guid taskId, Guid lineId, LocationFullRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(
            tenantId,
            taskId,
            lineId,
            request.LeaseToken,
            request.LocationId,
            request.Note?.Trim(),
            request.PhotoFileIds,
            request.OccurredAt,
            request.DeviceId?.Trim() ?? string.Empty);
    }
}

/// <summary>Que la tarea sea un almacenamiento dirigido, que la línea esté abierta, la ventana de <c>OccurredAt</c> y que el bin sea
/// de la bodega los decide el handler y la tarea, que ven la línea y la bodega.</summary>
public sealed class LocationFullTaskLineValidator : AbstractValidator<LocationFullTaskLineCommand>
{
    public LocationFullTaskLineValidator()
    {
        RuleFor(command => command.DeviceId).MustBeADeviceId();
        RuleFor(command => command.LocationId).NotEqual(Guid.Empty);
        RuleFor(command => command.Note)
            .Must(note => note is null || note.Trim().Length <= Incident.NoteMaxLength)
            .WithMessage($"The note has at most {Incident.NoteMaxLength} characters.")
            .Must(TextRules.HasNoNullCharacter)
            .WithMessage("La nota tiene un carácter no válido.");
        RuleFor(command => command.OccurredAt).NotNull();
    }
}

/// <summary>
/// «Ubicación llena» en un almacenamiento dirigido (spec T4 §5.5): el operario escaneó el bin que el servidor le sugirió y no cabe.
/// Deja una novedad <c>LocationFull</c> cuyo sujeto es <b>el bin lleno</b> (con su <c>Count</c> ciego de verificación, DA-44), y
/// recalcula las sugerencias de la línea sin <b>ningún</b> bin reportado lleno para ella. <b>No toca el ledger.</b> Ruta IK, por el
/// mismo molde que <c>confirm</c>: el orden de bloqueos es operario → tarea → <c>count-key</c> y el <c>Count</c> abierto →
/// <c>incident-seq</c> → <c>task-seq</c>; no hay saldos que bloquear.
/// </summary>
public sealed class LocationFullTaskLineHandler(
    OperatorLineRunner runner,
    IWarehouseRepository warehouses,
    TaskIncidentRecorder recorder,
    PutawaySuggester suggester,
    IValidator<LocationFullTaskLineCommand> validator)
    : ICommandHandler<LocationFullTaskLineCommand, TaskDto>
{
    public async Task<TaskDto> HandleAsync(LocationFullTaskLineCommand command, CancellationToken cancellationToken)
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
                "location-full",
                command,
                null),
            (context, ct) => ApplyAsync(command, occurredAt, context, ct),
            cancellationToken);
    }

    private async Task ApplyAsync(
        LocationFullTaskLineCommand command, DateTimeOffset occurredAt, OperatorLineContext context, CancellationToken cancellationToken)
    {
        var (task, line, member) = (context.Task, context.Line, context.MemberId);

        // Sólo un almacenamiento dirigido sugiere bins, y sólo una línea abierta tiene a dónde llevar lo que falta.
        if (task.Type != WarehouseTaskType.Putaway)
        {
            throw new TaskTransitionException(task.Status.ToString(), "location-full");
        }

        if (line.Status != TaskLineStatus.Open)
        {
            throw new TaskTransitionException(line.Status.ToString(), "location-full");
        }

        var warehouse = await warehouses.GetAsync(command.TenantId, task.WarehouseId, cancellationToken)
            ?? throw WmsNotFound.Warehouse(task.WarehouseId.Value);
        var bin = warehouse.FindLocation(new LocationId(command.LocationId));
        // Como el destino de confirm (spec §5.4): física, de la bodega, que admita almacenamiento y distinta del origen (el muelle admite
        // almacenamiento pero no es un bin al que se lleve nada: reportarlo lleno no tiene sentido).
        if (bin is null || bin.IsVirtual || !bin.AllowsStorage || bin.Id == line.FromLocationId)
        {
            throw new WmsDomainException(
                WmsErrorCodes.TaskLocationInvalid,
                "Esa ubicación no sirve: tiene que ser otra ubicación física de la bodega que admita almacenamiento.");
        }

        task.ReportLocationFull(
            member, command.LeaseToken, command.DeviceId, line.Id, context.Now, occurredAt, context.MemberIsBusy);

        // Un bin bloqueado o en conteo reportado lleno se ignora en silencio (decisión del owner, 2026-12-04): ya no recibe mercancía, así que
        // ni la novedad ni su Count ciego de verificación aportan nada. Lo demás sigue igual (versión, lease y sugerencia recalculada), para
        // que la respuesta tenga la forma de siempre y el operario reciba un destino nuevo sin ver un error.
        if (bin.Status == LocationStatus.Active)
        {
            // El sujeto es el bin lleno, no el origen de la línea: el Count que la novedad pide cuenta lo que hay ahí de verdad. En una línea de
            // placa (T4b §5.6, D-5) lleva la placa y no hay variante: sin Count (LockVerificationAsync no lo genera sin variante).
            var subject = new IncidentSubject(
                task.Id,
                line.Id,
                bin.Id,
                line.VariantId,
                line.LotId,
                StockStatus.Available,
                null,
                null,
                HandlingUnitId: line.IsHandlingUnitLine ? line.HandlingUnitId : null);
            await recorder.ReportAsync(
                task,
                subject,
                IncidentType.LocationFull,
                command.Note,
                command.PhotoFileIds,
                member,
                command.DeviceId,
                context.OperationKey,
                occurredAt,
                context.Now,
                cancellationToken);
        }

        // El suggester ya descarta los bins guardados como llenos para la línea; falta éste, porque la novedad de arriba todavía no está guardada.
        await suggester.SuggestLineAsync(task, line, new HashSet<LocationId> { bin.Id }, cancellationToken);
    }
}
