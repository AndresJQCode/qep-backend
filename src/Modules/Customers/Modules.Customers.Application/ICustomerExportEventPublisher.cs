namespace Modules.Customers.Application;

/// <summary>
/// Encola el aviso de que una exportacion quedo lista, para que Notifications le mande el correo a
/// quien la pidio.
///
/// Va por outbox y no por una llamada directa al modulo de notificaciones por dos razones: el aviso
/// commitea en la misma transaccion que la auditoria —o se registran los dos o ninguno— y un fallo
/// del proveedor de correo no puede tumbar el request que ya subio el archivo.
///
/// El evento lleva el <c>fileId</c> y no una URL prefirmada: Notifications arma el enlace a la
/// pantalla de la SPA que pide <c>download-url</c> con la sesion de quien lo abre, asi no conoce
/// <c>Modules.Storage</c> y nadie puede reenviar un enlace que descargue sin sesion.
/// </summary>
public interface ICustomerExportEventPublisher
{
    void Publish(
        Guid tenantId,
        Guid subjectId,
        Guid fileId,
        string fileName,
        int customerCount,
        DateTimeOffset expiresAt,
        DateTimeOffset occurredAt);
}
