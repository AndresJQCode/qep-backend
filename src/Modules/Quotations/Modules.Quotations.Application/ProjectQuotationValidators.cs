using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

// Spec 2026-12-15 §2. Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da el código, el validador da el
// campo. Públicos a propósito: AddValidatorsFromAssemblyContaining sólo registra los tipos públicos, y un validador que no se
// registra deja el endpoint sin validar. Las claves son la ruta CLR del cuerpo; ApiExceptionHandler las baja a camelCase.

/// <summary>La cabecera de una cotización de proyecto, la misma al crear y al editar: nombre y pedido del cliente con texto, y el
/// líder y el estimador elegidos. Que sean membresías activas lo comprueba <see cref="ProjectPlanMembers"/>.</summary>
public abstract class ProjectQuotationWriteValidator<TRequest> : AbstractValidator<TRequest>
    where TRequest : IProjectQuotationHeaderRequest
{
    protected ProjectQuotationWriteValidator()
    {
        RuleFor(request => request.Name).MustBeTheProjectName();
        RuleFor(request => request.ClientRequest)
            .Cascade(CascadeMode.Stop)
            .Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage("Escribe lo que pidió el cliente.")
            .Must(text => text!.Trim().Length <= ProjectPlanLimits.ClientRequestMaxLength)
            .WithMessage($"Lo que pidió el cliente admite hasta {ProjectPlanLimits.ClientRequestMaxLength} caracteres.");
        RuleFor(request => request.LeadMemberId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige quién lidera la cotización.");
        RuleFor(request => request.EstimatorMemberId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige quién estima el alcance.");
    }
}

public sealed class CreateProjectQuotationValidator : ProjectQuotationWriteValidator<CreateProjectQuotationRequest>
{
    public CreateProjectQuotationValidator() =>
        RuleFor(request => request.ClientId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige el cliente de la cotización.");
}

public sealed class UpdateProjectQuotationValidator : ProjectQuotationWriteValidator<UpdateProjectQuotationRequest>;

/// <summary>El nombre del proyecto, el mismo al crear, al editar y al duplicar: con texto y hasta
/// <see cref="ProjectPlanLimits.NameMaxLength"/> caracteres tras recortar.</summary>
internal static class ProjectNameRules
{
    public static IRuleBuilderOptions<T, string?> MustBeTheProjectName<T>(this IRuleBuilderInitial<T, string?> rule) =>
        rule.Cascade(CascadeMode.Stop)
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("Escribe el nombre del proyecto.")
            .Must(name => name!.Trim().Length <= ProjectPlanLimits.NameMaxLength)
            .WithMessage($"El nombre del proyecto admite hasta {ProjectPlanLimits.NameMaxLength} caracteres.");
}

/// <summary>Duplicar (spec 794): la clave del reintento es obligatoria; el nombre y el cliente, sólo si vienen. Ausentes usan los
/// del original; en blanco no vale.</summary>
public sealed class DuplicateProjectQuotationValidator : AbstractValidator<DuplicateProjectQuotationRequest>
{
    public DuplicateProjectQuotationValidator()
    {
        RuleFor(request => request.ClientRequestId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta el identificador de la petición.");
        RuleFor(request => request.Name).MustBeTheProjectName().When(request => request.Name is not null);
        RuleFor(request => request.CustomerId)
            .Must(id => id != Guid.Empty).WithMessage("Elige el cliente de la cotización.");
    }
}

/// <summary>
/// El alcance que guarda el estimador (spec 2026-12-15 §2). Las claves son la ruta CLR del cuerpo
/// (<c>Phases[0].Items[1].Estimates[0].Hours</c>); <c>ApiExceptionHandler</c> las baja a camelCase. Un nombre de fase o un texto de
/// ítem vacíos valen (D-7): el alcance se guarda mientras se escribe, y <c>missing[]</c> los reporta. El dominio
/// (<see cref="ProjectPlanScope.Create"/>) es la red de estas mismas reglas.
/// </summary>
public sealed class ProjectPlanScopeValidator : AbstractValidator<SaveProjectScopeRequest>
{
    public ProjectPlanScopeValidator()
    {
        RuleFor(request => request.Phases).NotNull().WithMessage("Falta la lista de fases del alcance.");
        RuleFor(request => request.Items).NotNull().WithMessage("Falta la lista de ítems sueltos del alcance.");
        RuleFor(request => request.Phases)
            .Must(phases => phases is null || phases.Count <= ProjectPlanLimits.Phases)
            .WithMessage($"El alcance admite hasta {ProjectPlanLimits.Phases} fases.");
        // El tope cuenta los ítems de las fases más los sueltos, y se marca en la lista de sueltos, que es la que se pasa.
        RuleFor(request => request.Items)
            .Must((request, _) => CountItems(request) <= ProjectPlanLimits.Items)
            .WithMessage($"El alcance admite hasta {ProjectPlanLimits.Items} ítems en total.");
        RuleFor(request => request.Assumptions).MaximumLength(ProjectPlanLimits.NotesMaxLength)
            .WithMessage($"Los supuestos admiten hasta {ProjectPlanLimits.NotesMaxLength} caracteres.");
        RuleFor(request => request.Exclusions).MaximumLength(ProjectPlanLimits.NotesMaxLength)
            .WithMessage($"Las exclusiones admiten hasta {ProjectPlanLimits.NotesMaxLength} caracteres.");

        RuleForEach(request => request.Phases)
            .NotNull().WithMessage("Una fase del alcance viene vacía.")
            .ChildRules(phase =>
            {
                phase.RuleFor(value => value!.Id)
                    .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta el identificador de la fase.");
                phase.RuleFor(value => value!.Name)
                    .Must(name => name is null || name.Trim().Length <= ProjectPlanLimits.PhaseNameMaxLength)
                    .WithMessage($"El nombre de la fase admite hasta {ProjectPlanLimits.PhaseNameMaxLength} caracteres.");
                phase.RuleFor(value => value!.Optional).NotNull().WithMessage("Indica si la fase es opcional.");
                // Tarjeta 798: ausente o null pasan (conservar o sin duración). Lo demás tiene que ser un entero en rango.
                phase.RuleFor(value => value!.DurationBusinessDays)
                    .Must(duration => ProjectPhaseDurationChoice.TryRead(duration, out var choice)
                        && choice.Days is >= ProjectPlanLimits.MinPhaseBusinessDays and <= ProjectPlanLimits.MaxPhaseBusinessDays)
                    .WithMessage(
                        $"La duración de la fase va de {ProjectPlanLimits.MinPhaseBusinessDays} a {ProjectPlanLimits.MaxPhaseBusinessDays} días hábiles, sin decimales; déjala vacía si no la sabes.")
                    .When(value => value!.DurationBusinessDays.ValueKind
                        is not (System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Null));
                phase.RuleFor(value => value!.Items).NotNull().WithMessage("Falta la lista de ítems de la fase.");
                phase.RuleForEach(value => value!.Items).NotNull().WithMessage("Un ítem del alcance viene vacío.")
                    .ChildRules(AddItemRules);
            });
        RuleForEach(request => request.Items)
            .NotNull().WithMessage("Un ítem del alcance viene vacío.")
            .ChildRules(AddItemRules);

        // El id de una fase o de un ítem aparece una sola vez en todo el alcance: se marca la segunda aparición.
        RuleFor(request => request).Custom((request, context) =>
        {
            var seen = new HashSet<Guid>();
            void Check(Guid? id, string path)
            {
                if (id is { } value && value != Guid.Empty && !seen.Add(value))
                {
                    context.AddFailure(path, "Ese identificador ya está en otra fase o en otro ítem del alcance.");
                }
            }

            for (var phaseIndex = 0; phaseIndex < (request.Phases?.Count ?? 0); phaseIndex++)
            {
                var phase = request.Phases![phaseIndex];
                Check(phase?.Id, $"Phases[{phaseIndex}].Id");
                for (var itemIndex = 0; itemIndex < (phase?.Items?.Count ?? 0); itemIndex++)
                {
                    Check(phase!.Items![itemIndex]?.Id, $"Phases[{phaseIndex}].Items[{itemIndex}].Id");
                }
            }

            for (var itemIndex = 0; itemIndex < (request.Items?.Count ?? 0); itemIndex++)
            {
                Check(request.Items![itemIndex]?.Id, $"Items[{itemIndex}].Id");
            }
        });
    }

    private static int CountItems(SaveProjectScopeRequest request) =>
        (request.Phases?.Sum(phase => phase?.Items?.Count ?? 0) ?? 0) + (request.Items?.Count ?? 0);

    private static void AddItemRules(InlineValidator<ProjectPlanItemRequest?> item)
    {
        item.RuleFor(value => value!.Id)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta el identificador del ítem.");
        item.RuleFor(value => value!.Text)
            .Must(text => text is null || text.Trim().Length <= ProjectPlanLimits.ItemTextMaxLength)
            .WithMessage($"El texto del ítem admite hasta {ProjectPlanLimits.ItemTextMaxLength} caracteres.");
        item.RuleFor(value => value!.Detail).MaximumLength(ProjectPlanLimits.ItemDetailMaxLength)
            .WithMessage($"El detalle del ítem admite hasta {ProjectPlanLimits.ItemDetailMaxLength} caracteres.");
        item.RuleFor(value => value!.Estimates).NotNull().WithMessage("Falta la lista de estimaciones del ítem.");
        item.RuleForEach(value => value!.Estimates)
            .NotNull().WithMessage("Una estimación viene vacía.")
            .ChildRules(estimate =>
            {
                estimate.RuleFor(value => value!.RoleId)
                    .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige el rol de la estimación.");
                estimate.RuleFor(value => value!.Hours)
                    .Cascade(CascadeMode.Stop)
                    .NotNull().WithMessage("Escribe las horas de la estimación.")
                    .GreaterThan(0m).WithMessage("Las horas deben ser mayores que cero.")
                    .LessThanOrEqualTo(ProjectPlanLimits.MaxHours)
                    .WithMessage($"Las horas admiten hasta {ProjectPlanLimits.MaxHours:0}.")
                    .Must(hours => decimal.Round(hours!.Value, 2) == hours)
                    .WithMessage("Las horas admiten hasta dos decimales.");
            });
        // Un rol a lo sumo una vez por ítem: se marca la segunda aparición.
        item.RuleFor(value => value!.Estimates).Custom((estimates, context) =>
        {
            var seen = new HashSet<Guid>();
            for (var index = 0; index < (estimates?.Count ?? 0); index++)
            {
                if (estimates![index]?.RoleId is { } roleId && roleId != Guid.Empty && !seen.Add(roleId))
                {
                    context.AddFailure($"Estimates[{index}].RoleId", "Ese rol ya tiene horas en este ítem.");
                }
            }
        });
    }
}

/// <summary>
/// El precio que guarda el líder y que la vista previa calcula (spec 2026-12-15 de precio). Las claves son la ruta CLR del cuerpo
/// (<c>Milestones[0].Name</c>, <c>Phases[1].Price</c>); <c>ApiExceptionHandler</c> las baja a camelCase. Los precios van de 0 al tope de
/// la columna, con dos decimales; las tarifas, de 0 a <see cref="ProjectPricingLimits.MaxHourlyRate"/>. Que las fases y los ítems sean
/// los del alcance, que los valores sumen y que el plan de pagos cuadre lo comprueba <see cref="ProjectPricingApplication"/>, que ve
/// la cotización. La vigencia no se exige aquí: la exige «lista».
/// </summary>
public sealed class ProjectPricingValidator : AbstractValidator<SaveProjectPricingRequest>
{
    public ProjectPricingValidator()
    {
        RuleFor(request => request.PricingMode)
            .Must(mode => Enum.TryParse<ProjectPricingMode>(mode, ignoreCase: true, out _) && !int.TryParse(mode, out _))
            .WithMessage("Elige cómo se precia el proyecto: por fase o un precio global.");
        RuleFor(request => request.BillingMode)
            .Must(mode => TryBillingMode(mode, out _))
            .WithMessage("Elige cómo se cobra el proyecto: fijo o por lo ejecutado.");
        // Tarjeta 637: ausente o null pasan (conservar o el último día del mes). Un valor que no es un entero de 1 a 28 se marca en
        // cutDay; uno válido con un cobro que no es «por lo ejecutado» también. Si el cobro no se lee, sólo se marca billingMode.
        RuleFor(request => request.CutDay)
            .Cascade(CascadeMode.Stop)
            .Must(cutDay => ProjectCutDayChoice.TryRead(cutDay, out var choice)
                && choice.Day is >= ProjectPricingLimits.MinCutDay and <= ProjectPricingLimits.MaxCutDay)
            .WithMessage(
                $"El día de corte va de {ProjectPricingLimits.MinCutDay} a {ProjectPricingLimits.MaxCutDay}; déjalo vacío para cortar el último día del mes.")
            .Must((request, cutDay) => !(TryBillingMode(request.BillingMode, out var mode) && !ProjectBillingTerms.AdmitsCutDay(mode)))
            .WithMessage("El día de corte sólo aplica cuando se cobra por lo ejecutado.")
            .When(request => request.CutDay.ValueKind is not (System.Text.Json.JsonValueKind.Undefined or System.Text.Json.JsonValueKind.Null));
        RuleFor(request => request.AdvanceRequired)
            .Must((request, _) => request.Milestones?.Any(milestone => milestone is not null
                && IsTrigger(milestone.Trigger, ProjectMilestoneTrigger.Approval)) == true)
            .When(request => request.AdvanceRequired == true)
            .WithMessage("Para exigir el anticipo, agrega un hito que se cobre al aprobar.");
        RuleFor(request => request.GlobalPrice)
            .Must(IsPrice).When(request => request.GlobalPrice is not null).WithMessage(PriceMessage);
        RuleFor(request => request.PricesCurrency)
            .Must(currency => !string.IsNullOrWhiteSpace(currency))
            .WithMessage("Indica la moneda en la que escribiste los precios.");

        RuleFor(request => request.Rates).NotNull().WithMessage("Falta la lista de tarifas.");
        RuleForEach(request => request.Rates)
            .NotNull().WithMessage("Una tarifa viene vacía.")
            .ChildRules(rate =>
            {
                rate.RuleFor(value => value!.RoleId)
                    .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige el rol de la tarifa.");
                rate.RuleFor(value => value!.HourlyRate)
                    .Cascade(CascadeMode.Stop)
                    .NotNull().WithMessage("Escribe la tarifa por hora.")
                    .GreaterThanOrEqualTo(0m).WithMessage("La tarifa no puede ser negativa.")
                    .LessThanOrEqualTo(ProjectPricingLimits.MaxHourlyRate).WithMessage("La tarifa es demasiado alta.")
                    .Must(value => decimal.Round(value!.Value, 2) == value).WithMessage("La tarifa admite hasta dos decimales.");
            });

        RuleFor(request => request.Phases).NotNull().WithMessage("Falta la lista de fases.");
        RuleForEach(request => request.Phases)
            .NotNull().WithMessage("Una fase viene vacía.")
            .ChildRules(phase =>
            {
                phase.RuleFor(value => value!.Id)
                    .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta el identificador de la fase.");
                phase.RuleFor(value => value!.Optional).NotNull().WithMessage("Indica si la fase es opcional.");
                phase.RuleFor(value => value!.Price)
                    .Must(IsPrice).When(value => value!.Price is not null).WithMessage(PriceMessage);
            });

        RuleFor(request => request.Items).NotNull().WithMessage("Falta la lista de ítems.");
        RuleForEach(request => request.Items)
            .NotNull().WithMessage("Un ítem viene vacío.")
            .ChildRules(item =>
            {
                item.RuleFor(value => value!.Id)
                    .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta el identificador del ítem.");
                item.RuleFor(value => value!.Value)
                    .Must(IsPrice).When(value => value!.Value is not null).WithMessage(PriceMessage);
            });

        RuleFor(request => request.Support).ChildRules(support =>
        {
            support.RuleFor(value => value!.Days)
                .Must(days => days is null or >= 0 and <= ProjectPricingLimits.MaxSupportDays)
                .WithMessage($"Los días de soporte van de 0 a {ProjectPricingLimits.MaxSupportDays}.");
            support.RuleFor(value => value!.Price)
                .Must(IsPrice).When(value => value!.Price is not null).WithMessage(PriceMessage);
        }).When(request => request.Support is not null);

        RuleFor(request => request.Milestones).NotNull().WithMessage("Falta la lista de hitos del plan de pagos.");
        RuleFor(request => request.Milestones)
            .Must(milestones => milestones is null || milestones.Count <= ProjectPricingLimits.Milestones)
            .WithMessage($"El plan de pagos admite hasta {ProjectPricingLimits.Milestones} hitos.");
        RuleForEach(request => request.Milestones)
            .NotNull().WithMessage("Un hito viene vacío.")
            .ChildRules(milestone =>
            {
                milestone.RuleFor(value => value!.Id)
                    .Must(id => id is { } value && value != Guid.Empty).WithMessage("Falta el identificador del hito.");
                milestone.RuleFor(value => value!.Name)
                    .Cascade(CascadeMode.Stop)
                    .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("Escribe el nombre del hito.")
                    .Must(name => name!.Trim().Length <= ProjectPricingLimits.MilestoneNameMaxLength)
                    .WithMessage($"El nombre del hito admite hasta {ProjectPricingLimits.MilestoneNameMaxLength} caracteres.");
                milestone.RuleFor(value => value!.Trigger)
                    .Must(trigger => Enum.TryParse<ProjectMilestoneTrigger>(trigger, ignoreCase: true, out _) && !int.TryParse(trigger, out _))
                    .WithMessage("Elige cuándo se cobra el hito.");
                milestone.RuleFor(value => value!.PhaseId)
                    .Must(id => id is { } value && value != Guid.Empty)
                    .When(value => IsTrigger(value!.Trigger, ProjectMilestoneTrigger.PhaseDelivery))
                    .WithMessage("Elige la fase que se entrega.");
                milestone.RuleFor(value => value!.Date)
                    .NotNull().When(value => IsTrigger(value!.Trigger, ProjectMilestoneTrigger.Date))
                    .WithMessage("Escribe la fecha del cobro.");
                milestone.RuleFor(value => value!.Unit)
                    .Must(unit => Enum.TryParse<ProjectMilestoneUnit>(unit, ignoreCase: true, out _) && !int.TryParse(unit, out _))
                    .WithMessage("Elige si el hito es un porcentaje o un valor.");
                milestone.RuleFor(value => value!.Amount)
                    .Cascade(CascadeMode.Stop)
                    .NotNull().WithMessage("Escribe el monto del hito.")
                    .Must(amount => decimal.Round(amount!.Value, 2) == amount).WithMessage("El monto admite hasta dos decimales.")
                    .Must(amount => amount > 0m).WithMessage("El monto del hito tiene que ser mayor que cero.")
                    .Must((value, amount) =>
                        amount <= (string.Equals(value!.Unit, nameof(ProjectMilestoneUnit.Percent), StringComparison.OrdinalIgnoreCase)
                            ? 100m
                            : ProjectPricingLimits.MaxPrice))
                    .WithMessage("El monto del hito es demasiado alto.");
            });

        // Un rol, una fase, un ítem o un hito aparecen una sola vez: se marca la segunda aparición.
        RuleFor(request => request).Custom((request, context) =>
        {
            Repeated(context, request.Rates?.Select(rate => rate?.RoleId), "Rates", "RoleId");
            Repeated(context, request.Phases?.Select(phase => phase?.Id), "Phases", "Id");
            Repeated(context, request.Items?.Select(item => item?.Id), "Items", "Id");
            Repeated(context, request.Milestones?.Select(milestone => milestone?.Id), "Milestones", "Id");
        });
    }

    private const string PriceMessage = "Los precios van de 0 al máximo que admite el documento, con dos decimales.";

    private static bool IsPrice(decimal? price) =>
        price is { } value && value >= 0m && value <= ProjectPricingLimits.MaxPrice && decimal.Round(value, 2) == value;

    private static bool TryBillingMode(string? value, out ProjectBillingMode mode) =>
        Enum.TryParse(value, ignoreCase: true, out mode) && !int.TryParse(value, out _);

    private static bool IsTrigger(string? trigger, ProjectMilestoneTrigger expected) =>
        Enum.TryParse<ProjectMilestoneTrigger>(trigger, ignoreCase: true, out var parsed) && parsed == expected;

    private static void Repeated(
        FluentValidation.ValidationContext<SaveProjectPricingRequest> context,
        IEnumerable<Guid?>? ids,
        string list,
        string field)
    {
        if (ids is null)
        {
            return;
        }

        var seen = new HashSet<Guid>();
        var index = 0;
        foreach (var id in ids)
        {
            if (id is { } value && value != Guid.Empty && !seen.Add(value))
            {
                context.AddFailure($"{list}[{index}].{field}", "Ese identificador ya está en la lista.");
            }

            index++;
        }
    }
}

/// <summary>Qué muestra al cliente la vista que se envía: las dos casillas son obligatorias, para que ausente no sea «apagado».
/// <c>showSchedule</c> va sin regla porque ahí ausente o <c>null</c> conserva lo guardado.</summary>
public sealed class ProjectClientViewValidator : AbstractValidator<SaveProjectClientViewRequest>
{
    public ProjectClientViewValidator()
    {
        RuleFor(request => request.ShowPhasePrices).NotNull().WithMessage("Indica si el cliente ve el precio de cada fase.");
        RuleFor(request => request.ShowHours).NotNull().WithMessage("Indica si el cliente ve las horas.");
    }
}

/// <summary>La nota de «devolver a estimación»: opcional, hasta <see cref="ProjectPlanLimits.ReturnNoteMaxLength"/> caracteres.</summary>
public sealed class ReturnToEstimationValidator : AbstractValidator<ReturnToEstimationRequest>
{
    public ReturnToEstimationValidator() =>
        RuleFor(request => request.Note)
            .Must(note => note is null || note.Trim().Length <= ProjectPlanLimits.ReturnNoteMaxLength)
            .WithMessage($"La nota admite hasta {ProjectPlanLimits.ReturnNoteMaxLength} caracteres.");
}

/// <summary>
/// Aprobar a mano (spec 2026-12-15 de aprobación): la fecha es obligatoria (que no sea futura en la zona de la empresa lo comprueba
/// el caso de uso, que conoce el calendario del espacio de trabajo), el medio es uno de los de una persona (<c>Link</c> es de la
/// aprobación por enlace) y las fases aceptadas viajan completas, sin vacías ni repetidas y a lo sumo
/// <see cref="ProjectPlanLimits.Phases"/>. Que sean fases opcionales de esta cotización también lo comprueba el caso de uso.
/// </summary>
public sealed class ApproveProjectQuotationValidator : AbstractValidator<ApproveProjectQuotationRequest>
{
    public ApproveProjectQuotationValidator()
    {
        RuleFor(request => request.ApprovedOn)
            .NotNull().WithMessage("Escribe qué día dijo que sí el cliente.");
        RuleFor(request => request.Channel)
            .Must(IsMeansOfAPerson)
            .WithMessage("Elige cómo te dijo que sí el cliente: Phone, Meeting, WhatsApp, Email u Other.");
        RuleFor(request => request.AcceptedOptionalPhaseIds).MustBeTheAcceptedOptionalPhases();
    }

    /// <summary>El medio con que el cliente dijo que sí, por nombre, o <c>null</c> si no es uno de una persona.</summary>
    internal static ProjectApprovalChannel? ParseMeansOfAPerson(string? channel)
    {
        // Por nombre, sin Enum.TryParse: éste acepta números y listas con coma ("Meeting,Email" daría un valor sin nombre).
        var name = Enum.GetNames<ProjectApprovalChannel>()
            .FirstOrDefault(candidate => string.Equals(candidate, channel?.Trim(), StringComparison.OrdinalIgnoreCase));
        return name is not null && Enum.Parse<ProjectApprovalChannel>(name) is var parsed && parsed != ProjectApprovalChannel.Link
            ? parsed
            : null;
    }

    private static bool IsMeansOfAPerson(string? channel) => ParseMeansOfAPerson(channel) is not null;
}

/// <summary>La vista previa de la aprobación (tarjeta 526): la misma regla de fases que aprobar, sin fecha ni medio.</summary>
public sealed class PreviewProjectApprovalValidator : AbstractValidator<PreviewProjectApprovalRequest>
{
    public PreviewProjectApprovalValidator() =>
        RuleFor(request => request.AcceptedOptionalPhaseIds).MustBeTheAcceptedOptionalPhases();
}

/// <summary>
/// La regla de las fases opcionales que acepta el cliente, compartida por aprobar a mano, aprobar por el enlace y la vista previa (spec
/// 2026-12-15 de envío): la lista viaja completa (vacía si no aceptó ninguna), sin ids vacíos ni repetidos y a lo sumo
/// <see cref="ProjectPlanLimits.Phases"/>. Que sean fases opcionales de esta cotización lo comprueba <see cref="ProjectAcceptedPhases"/>.
/// </summary>
internal static class AcceptedOptionalPhaseRules
{
    public static IRuleBuilderOptions<T, IReadOnlyList<Guid>?> MustBeTheAcceptedOptionalPhases<T>(
        this IRuleBuilderInitial<T, IReadOnlyList<Guid>?> rule) =>
        rule.Cascade(CascadeMode.Stop)
            .NotNull().WithMessage("Falta la lista de fases opcionales que aceptó el cliente (vacía si no aceptó ninguna).")
            .Must(ids => ids!.All(id => id != Guid.Empty)).WithMessage("Una fase aceptada viene sin identificador.")
            .Must(ids => ids!.Distinct().Count() == ids!.Count).WithMessage("No repitas la misma fase aceptada.")
            .Must(ids => ids!.Count <= ProjectPlanLimits.Phases)
            .WithMessage($"Una cotización admite hasta {ProjectPlanLimits.Phases} fases.");
}

/// <summary>El comentario: texto de 1 a <see cref="ProjectPlanLimits.CommentTextMaxLength"/> tras recortar y a lo sumo
/// <see cref="ProjectPlanLimits.CommentMaxFiles"/> archivos distintos. Que cada archivo sea de esta cotización y esté disponible lo
/// comprueba el caso de uso: su código depende de Storage.</summary>
public sealed class AddProjectCommentValidator : AbstractValidator<AddProjectCommentRequest>
{
    public AddProjectCommentValidator()
    {
        RuleFor(request => request.Text)
            .Cascade(CascadeMode.Stop)
            .Must(text => !string.IsNullOrWhiteSpace(text)).WithMessage("Escribe el comentario.")
            .Must(text => text!.Trim().Length <= ProjectPlanLimits.CommentTextMaxLength)
            .WithMessage($"El comentario admite hasta {ProjectPlanLimits.CommentTextMaxLength} caracteres.");
        RuleFor(request => request.FileIds)
            .Must(ids => ids is null || ids.Count <= ProjectPlanLimits.CommentMaxFiles)
            .WithMessage($"Un comentario admite hasta {ProjectPlanLimits.CommentMaxFiles} archivos.")
            .Must(ids => ids is null || ids.Distinct().Count() == ids.Count)
            .WithMessage("No repitas el mismo archivo en un comentario.");
    }
}

/// <summary>Lo que se declara antes de subir un adjunto: las reglas de <see cref="ProjectCommentAttachmentRules"/> (PDF, JPG, PNG o
/// WEBP, hasta 10 MB y un nombre simple), cada una en su campo. Storage vuelve a revisar la declaración.</summary>
public sealed class OpenProjectCommentAttachmentValidator : AbstractValidator<ProjectCommentAttachmentRequest>
{
    public OpenProjectCommentAttachmentValidator()
    {
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .Must(ProjectCommentAttachmentRules.IsValidName)
            .WithMessage($"El nombre del archivo debe ser un nombre simple de 1 a {ProjectCommentAttachmentRules.NameMaxLength} caracteres.")
            .Must(ProjectCommentAttachmentRules.HasAllowedExtension)
            .WithMessage("Sube un PDF o una imagen (JPG, PNG o WEBP).");
        RuleFor(request => request.MimeType)
            .Must((request, mimeType) => ProjectCommentAttachmentRules.IsAllowedType(request.Name, mimeType))
            .When(request => ProjectCommentAttachmentRules.IsValidName(request.Name)
                && ProjectCommentAttachmentRules.HasAllowedExtension(request.Name))
            .WithMessage("El tipo del archivo no corresponde a su extensión.");
        RuleFor(request => request.SizeBytes)
            .Must(size => size is { } value && ProjectCommentAttachmentRules.IsValidSize(value))
            .WithMessage("El archivo debe pesar entre 1 byte y 10 MB.");
    }
}
