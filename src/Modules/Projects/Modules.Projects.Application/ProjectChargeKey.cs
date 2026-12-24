namespace Modules.Projects.Application;

/// <summary>
/// La referencia de un cobro para quien llama desde afuera del módulo. No es <c>ProjectChargeReference</c>, que es interna: esa lleva el
/// <c>Project</c> ya cargado y la versión que leyó el cliente, y no puede cruzar un puerto.
/// </summary>
public sealed record ProjectChargeKey(Guid TenantId, Guid ProjectId, Guid ChargeId);
