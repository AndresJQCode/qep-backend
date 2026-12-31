using BuildingBlocks.Application;
using FluentValidation;
using Modules.Notifications.Domain;
using Modules.Tenancy.Application;

namespace Modules.Notifications.Application;

/// <summary>Spec 2026-11-28 §4.5: the registered installations of a member. Every method works on one membership of one tenant.</summary>
public interface IPushDeviceRepository
{
    /// <summary>
    /// Registers or renews the installation under the caller's membership, in one transaction: a token already held by another
    /// installation is deleted from there, an installation that came from another membership is moved (never two rows), and the
    /// membership keeps at most <see cref="PushDevice.MaxPerMember"/> devices (the one renewed longest ago goes). The last write wins,
    /// the session too: a registration without one leaves the installation with none.
    /// </summary>
    Task UpsertAsync(
        Guid tenantId,
        Guid memberId,
        Guid installationId,
        string platform,
        string token,
        Guid? sessionId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Deletes the installation only when it belongs to the caller's membership; otherwise it changes nothing.</summary>
    /// <returns>How many rows it deleted (0 or 1).</returns>
    Task<int> DeleteAsync(Guid tenantId, Guid memberId, Guid installationId, CancellationToken cancellationToken);
}

/// <summary>Body of <c>PUT …/me/devices/{installationId}</c>. Both are required; a missing one is the same 422 as an empty one.</summary>
public sealed record RegisterPushDeviceRequest(string? Platform, string? Token);

public sealed record RegisterPushDeviceCommand(Guid TenantId, Guid InstallationId, string Platform, string Token) : ICommand<bool>;

public sealed class RegisterPushDeviceValidator : AbstractValidator<RegisterPushDeviceCommand>
{
    public RegisterPushDeviceValidator()
    {
        RuleFor(command => command.Platform)
            .Must(PushDevice.IsValidPlatform)
            .WithMessage("La plataforma no es válida.");
        RuleFor(command => command.Token)
            .NotEmpty()
            .MaximumLength(PushDevice.TokenMaxLength)
            .WithMessage($"El token es obligatorio y admite hasta {PushDevice.TokenMaxLength} caracteres.");
    }
}

/// <summary>
/// Spec 2026-11-28 §4.5: idempotent registration (the last write wins, so no <c>If-Match</c> and no atomic audit). Session and active
/// membership of the route's tenant, 403 and never 404. The token is a credential: it is never logged (the repository logs ids).
/// </summary>
public sealed class RegisterPushDeviceHandler(
    IExecutionContext executionContext,
    IMembershipDirectory memberships,
    IPushDeviceRepository repository,
    IPushRegistrationSession session,
    IClock clock,
    IValidator<RegisterPushDeviceCommand> validator)
    : ICommandHandler<RegisterPushDeviceCommand, bool>
{
    public async Task<bool> HandleAsync(RegisterPushDeviceCommand command, CancellationToken cancellationToken)
    {
        var memberId = await InAppAuthorization.EnsureMemberAsync(executionContext, memberships, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        await repository.UpsertAsync(
            command.TenantId, memberId, command.InstallationId, command.Platform, command.Token, session.SessionId, clock.UtcNow,
            cancellationToken);
        return true;
    }
}

public sealed record UnregisterPushDeviceCommand(Guid TenantId, Guid InstallationId) : ICommand<bool>;

/// <summary>
/// Spec 2026-11-28 §4.5: deletes the installation only when it is the caller's membership's, and answers the same when it does not exist
/// or is another member's, so the route confirms nothing about which installations exist.
/// </summary>
public sealed class UnregisterPushDeviceHandler(
    IExecutionContext executionContext,
    IMembershipDirectory memberships,
    IPushDeviceRepository repository)
    : ICommandHandler<UnregisterPushDeviceCommand, bool>
{
    public async Task<bool> HandleAsync(UnregisterPushDeviceCommand command, CancellationToken cancellationToken)
    {
        var memberId = await InAppAuthorization.EnsureMemberAsync(executionContext, memberships, command.TenantId, cancellationToken);
        await repository.DeleteAsync(command.TenantId, memberId, command.InstallationId, cancellationToken);
        return true;
    }
}
