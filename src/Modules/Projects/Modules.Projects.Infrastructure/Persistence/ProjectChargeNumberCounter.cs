namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>Una fila por empresa con el siguiente consecutivo de cobro. Sólo la escribe <c>ProjectChargeNumberGenerator</c> por SQL; la
/// clase existe para que la migración cree la tabla.</summary>
internal sealed class ProjectChargeNumberCounter
{
    public Guid TenantId { get; set; }

    public long NextValue { get; set; }
}
