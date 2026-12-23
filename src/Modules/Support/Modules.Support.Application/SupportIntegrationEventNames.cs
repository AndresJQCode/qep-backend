namespace Modules.Support.Application;

/// <summary>
/// Los nombres de los eventos de integración que Soporte publica y otro módulo consume por nombre (spec 2026-12-15). Es el único lugar
/// donde vive cada literal: el publicador (<c>SupportIntegrationEvents</c>) apunta acá, y la copia que lee el consumidor (por ejemplo
/// <c>QuotationsSubscribedEvents</c>) se compara contra esta constante, no contra otro literal suelto. Un nombre publicado es contrato:
/// nunca se cambia sin versionarlo.
/// </summary>
public static class SupportIntegrationEventNames
{
    /// <summary><c>support.ticket.assignee-released.v1</c>: un responsable dejó de serlo de un ticket o tarea (reasignación, resuelto o cerrado).</summary>
    public const string AssigneeReleased = "support.ticket.assignee-released.v1";
}
