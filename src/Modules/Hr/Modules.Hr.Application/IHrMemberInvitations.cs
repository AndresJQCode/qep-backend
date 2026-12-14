namespace Modules.Hr.Application;

/// <summary>Puerto hacia la invitación de miembros de Tenancy (spec 2026-12-13); el adaptador vive en Bootstrapper.</summary>
public interface IHrMemberInvitations
{
    /// <summary>Invita al correo con el rol «Empleado» y devuelve el id de la membresía (nueva, renovada o la que ya había).
    /// Corre el caso de uso de Tenancy entero: sus rechazos salen tal cual.</summary>
    Task<Guid> InviteEmployeeAsync(
        Guid tenantId, string email, string displayName, string correlationId, CancellationToken cancellationToken);
}
