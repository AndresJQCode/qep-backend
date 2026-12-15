namespace Modules.Ai.Infrastructure.Persistence;

/// <summary>
/// Revisión de la rama, hallazgo 4 (spec 2026-11-17 copiloto D-C11): el candado de preguntas de un miembro,
/// <c>pg_advisory_xact_lock(Namespace, hashtext(tenant_id || ':' || user_id))</c> en la forma de dos claves. Serializa contar sus preguntas
/// del día y anotar la nueva: sin él, dos <c>POST</c> paralelos pasaban los dos el conteo. Se suelta con el commit o el rollback.
/// <para>El espacio es propio: ningún otro candado de dos claves lo usa; ver <see cref="BuildingBlocks.Application.AdvisoryLockNamespaces"/>,
/// que lo amarra con <c>AdvisoryLockNamespaceTests</c>.</para>
/// </summary>
internal static class CopilotAskLock
{
    public const int Namespace = BuildingBlocks.Application.AdvisoryLockNamespaces.CopilotAsk;

    public static string KeyFor(Guid tenantId, Guid userId) => $"{tenantId}:{userId}";
}
