namespace Modules.Hr.Application;

/// <summary>El estado de una membresía como lo necesita Hr; una invitación vencida cuenta como pendiente.</summary>
public enum HrMemberStatus
{
    Active,
    Pending,
    Suspended,
    Removed,
}

public sealed record HrMemberRef(Guid MemberId, string DisplayName, bool IsActive, HrMemberStatus Status);

/// <summary>Puerto hacia las membresías del tenant (Tenancy); el adaptador vive en Bootstrapper.</summary>
public interface IHrMemberDirectory
{
    /// <summary>Las membresías del tenant entre las pedidas, activas o no: una de otro tenant o inexistente no está en el resultado.</summary>
    Task<IReadOnlyList<HrMemberRef>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> memberIds, CancellationToken cancellationToken);

    /// <summary>Las membresías activas, por nombre y luego por id.</summary>
    Task<IReadOnlyList<HrMemberRef>> ListActiveAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// The active memberships whose role grants <paramref name="permission"/> (spec 2026-11-23 §9.1): the recipients of the medical
    /// exam reminders. By name, then by id. A suspended or removed one gets nothing, even if its role grants the permission.
    /// </summary>
    Task<IReadOnlyList<HrMemberRef>> ListWithPermissionAsync(Guid tenantId, string permission, CancellationToken cancellationToken);

    /// <summary>La membresía del tenant de un usuario (<c>Membership.UserId</c>): es el actor del historial de acciones.</summary>
    Task<HrMemberRef?> FindBySubjectAsync(Guid tenantId, Guid subjectId, CancellationToken cancellationToken);

    /// <summary>La membresía del tenant del usuario de ese correo, en cualquier estado; <c>null</c> si no hay usuario o no es
    /// miembro.</summary>
    Task<HrMemberRef?> FindByEmailAsync(Guid tenantId, string email, CancellationToken cancellationToken);
}
