using FluentValidation;
using Modules.Messaging.Domain;

namespace Modules.Messaging.Application;

// Spec 2026-12-06 §2: los equipos de la bandeja. Leer pide messaging.conversation.read; crear, editar y borrar, messaging.team.manage.

/// <summary>Opcional campo a campo para que un cuerpo incompleto salga 422 con el mapa <c>errors</c>, no 400 del binder.</summary>
public sealed record SaveTeamRequest(string? Name, IReadOnlyList<Guid>? MemberIds);

/// <summary>Los textos de <c>errors</c>, tuteando.</summary>
public static class TeamMessages
{
    public const string Name = "Escribe un nombre de hasta 60 caracteres.";

    public const string MemberIdsRequired = "Envía la lista de personas, aunque esté vacía.";

    public const string MemberIds = "Cada persona se elige una sola vez.";

    public const string UnknownMember = "Una de las personas no puede atender conversaciones en este negocio.";
}

/// <summary>Texto libre y listas: el validador da el campo que el dominio (<c>name_invalid</c>) no puede dar. Los nombres de propiedad van
/// tal cual (<c>Name</c>, <c>MemberIds</c>) para que el mapa <c>errors</c> case con el formulario.</summary>
public sealed class SaveTeamRequestValidator : AbstractValidator<SaveTeamRequest>
{
    public SaveTeamRequestValidator()
    {
        RuleFor(request => request.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= Team.NameMaxLength)
            .WithMessage(TeamMessages.Name);

        RuleFor(request => request.MemberIds).Cascade(CascadeMode.Stop)
            .NotNull().WithMessage(TeamMessages.MemberIdsRequired)
            .Must(ids => ids!.Distinct().Count() == ids!.Count).WithMessage(TeamMessages.MemberIds);
    }
}
