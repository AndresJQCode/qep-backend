using FluentValidation;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Application;

// Spec 2026-12-15 §2. Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el dominio da el código, el validador da el
// campo. Públicos a propósito: AddValidatorsFromAssemblyContaining sólo registra los tipos públicos, y un validador que no se
// registra deja el endpoint sin validar. Las claves son la ruta CLR del cuerpo; ApiExceptionHandler las baja a camelCase.

/// <summary>La cabecera de una cotización de proyecto, la misma al crear y al editar: nombre y pedido del cliente con texto, y el
/// líder y el estimador elegidos. Que sean membresías activas lo comprueba <see cref="ProjectPlanMembers"/>.</summary>
public abstract class ProjectQuotationHeaderValidator<TRequest> : AbstractValidator<TRequest>
    where TRequest : IProjectQuotationHeaderRequest
{
    protected ProjectQuotationHeaderValidator()
    {
        RuleFor(request => request.Name)
            .Cascade(CascadeMode.Stop)
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage("Escribe el nombre del proyecto.")
            .Must(name => name!.Trim().Length <= ProjectPlanLimits.NameMaxLength)
            .WithMessage($"El nombre del proyecto admite hasta {ProjectPlanLimits.NameMaxLength} caracteres.");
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

public sealed class CreateProjectQuotationValidator : ProjectQuotationHeaderValidator<CreateProjectQuotationRequest>
{
    public CreateProjectQuotationValidator() =>
        RuleFor(request => request.ClientId)
            .Must(id => id is { } value && value != Guid.Empty).WithMessage("Elige el cliente de la cotización.");
}

public sealed class UpdateProjectQuotationValidator : ProjectQuotationHeaderValidator<UpdateProjectQuotationRequest>;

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

/// <summary>La nota de «devolver a estimación»: opcional, hasta <see cref="ProjectPlanLimits.ReturnNoteMaxLength"/> caracteres.</summary>
public sealed class ReturnToEstimationValidator : AbstractValidator<ReturnToEstimationRequest>
{
    public ReturnToEstimationValidator() =>
        RuleFor(request => request.Note)
            .Must(note => note is null || note.Trim().Length <= ProjectPlanLimits.ReturnNoteMaxLength)
            .WithMessage($"La nota admite hasta {ProjectPlanLimits.ReturnNoteMaxLength} caracteres.");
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
