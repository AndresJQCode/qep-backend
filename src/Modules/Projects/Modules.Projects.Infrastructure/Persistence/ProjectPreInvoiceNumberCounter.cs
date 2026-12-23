namespace Modules.Projects.Infrastructure.Persistence;

/// <summary>Una fila por empresa con el siguiente consecutivo de prefactura. Sólo la escribe <c>ProjectNumberCounter</c> por SQL; la clase
/// existe para que la migración cree la tabla.</summary>
internal sealed class ProjectPreInvoiceNumberCounter
{
    public Guid TenantId { get; set; }

    public long NextValue { get; set; }
}
