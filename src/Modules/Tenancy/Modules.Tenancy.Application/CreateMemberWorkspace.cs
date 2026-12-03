using BuildingBlocks.Application;
using FluentValidation;
using Modules.Identity.Application;
using Modules.Tenancy.Domain;

namespace Modules.Tenancy.Application;

/// <summary><c>POST /api/v1/tenants/{tenantId}/workspaces</c> (spec 2026-12-02).</summary>
/// <param name="OriginTenantId">El workspace activo, desde donde se crea el nuevo.</param>
/// <param name="Data">Lo del formulario, con los valores por defecto del registro ya puestos.</param>
public sealed record CreateMemberWorkspaceCommand(
    TenantId OriginTenantId,
    TenantRegistrationData Data,
    string CorrelationId) : ICommand<MemberWorkspaceDto>;

/// <param name="TenantId">El del workspace nuevo.</param>
public sealed record MemberWorkspaceDto(Guid TenantId, Guid OwnerUserId);

/// <summary>
/// Sólo presencia, y el largo de los dos opcionales: el formato es del dominio, con los mismos códigos que
/// <c>register-tenant</c> (<c>tenancy.slug.invalid</c>…), y un límite acá los taparía. Los nombres de campo van sin el
/// <c>Data.</c> para que <c>errors</c> traiga los del formulario.
/// </summary>
public sealed class CreateMemberWorkspaceValidator : AbstractValidator<CreateMemberWorkspaceCommand>
{
    public CreateMemberWorkspaceValidator()
    {
        RuleFor(command => command.Data.DisplayName).NotEmpty().OverridePropertyName("DisplayName");
        RuleFor(command => command.Data.Slug).NotEmpty().OverridePropertyName("Slug");
        RuleFor(command => command.Data.TimeZone).MaximumLength(100).OverridePropertyName("TimeZone");
        RuleFor(command => command.Data.Language).MaximumLength(10).OverridePropertyName("Language");
    }
}

/// <summary>
/// No mira ningún permiso (DO-1): con el interruptor encendido puede cualquier miembro activo. Quién es miembro y si está
/// encendido lo relee <see cref="ITenantRegistration.RegisterMemberWorkspaceAsync"/> bajo el candado.
/// </summary>
public sealed class CreateMemberWorkspaceHandler(
    ITenantRegistration registration,
    IUserDirectory userDirectory,
    IExecutionContext executionContext,
    IValidator<CreateMemberWorkspaceCommand> validator)
    : ICommandHandler<CreateMemberWorkspaceCommand, MemberWorkspaceDto>
{
    public async Task<MemberWorkspaceDto> HandleAsync(
        CreateMemberWorkspaceCommand command, CancellationToken cancellationToken)
    {
        if (executionContext.TenantId != command.OriginTenantId)
        {
            throw new RequestForbiddenException(
                "authorization.denied", "The subject cannot create a workspace from this tenant.");
        }

        await validator.ValidateAndThrowAsync(command, cancellationToken);

        // El stub de desarrollo no prueba que el usuario exista (§ 8.4), y sin correo no hay candado que tomar.
        var userId = executionContext.SubjectId;
        var email = await userDirectory.GetEmailAsync(userId, cancellationToken)
            ?? throw new RequestForbiddenException("authorization.denied", "The subject is not a QEP user.");

        var tenantId = await registration.RegisterMemberWorkspaceAsync(
            command.OriginTenantId, userId, email, command.Data, command.CorrelationId, cancellationToken);
        return new MemberWorkspaceDto(tenantId, userId);
    }
}
