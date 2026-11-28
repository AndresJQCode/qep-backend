namespace Modules.Authorization.Infrastructure.Persistence;

/// <summary>
/// La marca de una plantilla con módulo ya sembrada en un tenant (spec 2026-11-28, plantillas de rol de bodega).
/// </summary>
/// <remarks>
/// Es sólo persistencia: con la fila no se vuelve a sembrar esa plantilla en ese tenant, así un rol borrado no revive al apagar
/// y volver a prender el módulo, y uno editado no se pisa. La marca por tenant de <see cref="RoleSeed"/> no sirve: un tenant
/// existente ya la tiene, y las plantillas con módulo llegan después.
/// </remarks>
internal sealed class RoleTemplateSeed
{
    public Guid TenantId { get; init; }

    public string TemplateKey { get; init; } = string.Empty;

    public DateTimeOffset SeededAt { get; init; }
}
