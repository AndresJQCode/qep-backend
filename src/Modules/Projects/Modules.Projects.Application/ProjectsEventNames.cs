namespace Modules.Projects.Application;

/// <summary>
/// Los eventos que Proyectos escribe en el outbox (spec 2026-12-20, rebanada 8). Públicos porque la prueba de paridad de Bootstrapper
/// compara el nombre con la copia que lee Notifications: ningún módulo referencia al otro, y un nombre que cambia en un solo lado deja al
/// dueño sin aviso y sin error.
/// </summary>
public static class ProjectsEventNames
{
    /// <summary>Un cronómetro llegó a 8 horas corriendo: la campana de su dueño lo avisa una sola vez, sin detenerlo. Payload
    /// <c>{ tenantId, timerId, memberId, projectId, storyId, storyKey, startedAt, occurredAt }</c>; <c>memberId</c> es la membresía del dueño
    /// y <c>storyKey</c> la clave «HU-n». Sin título de la historia ni nombre del proyecto.</summary>
    public const string TimerRunningLong = "projects.timer.running-long.v1";
}
