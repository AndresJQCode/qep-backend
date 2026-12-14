using System.Text.Json;
using BuildingBlocks.Application;
using BuildingBlocks.Domain.Localization;
using BuildingBlocks.Infrastructure.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Identity.Application;
using Modules.Notifications.Application;
using Modules.Notifications.Domain;
using Modules.Notifications.Infrastructure.Persistence;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Notifications.Infrastructure.Messaging;

/// <summary>
/// Lo que comparten los workers que consumen un evento del outbox de plataforma y mandan un correo
/// (spec 2026-09-13, A6): el loop, los candidatos, el reclamo, el aislamiento por mensaje y la
/// cancelación. Cada worker concreto declara su consumidor, su evento y su plantilla, y arma su
/// notificación en <see cref="DeliverAsync"/>.
///
/// No es un hosted service (spec 2026-11-13, D-7): los trece consumidores son definiciones singleton que drena en
/// secuencia un solo bucle, <see cref="NotificationsDeliveryWorker"/>. Antes cada uno sondeaba la base por su cuenta.
///
/// Garantía: dos réplicas nunca envían el mismo mensaje a la vez. Cada mensaje se reclama en el inbox
/// propio con un lease (<see cref="InboxClaims"/>) antes de enviar. Queda un residual, el mismo de
/// antes: si el proceso muere entre el envío y el guardado, el correo sale de nuevo cuando vence el
/// lease. Infobip no recibe una clave de idempotencia, así que eso no se puede cerrar del todo.
///
/// Spec 2026-12-11: un fallo transitorio del envío (timeout, red, 408, 429, 5xx) no cierra el mensaje: deja el reclamo
/// vivo y se reintenta al vencer su lease, que crece con el intento (<see cref="Leases"/>: 2, 5 y 15 min) y es la espera.
/// Tras <see cref="MaxAttempts"/> reclamos queda Failed. Un fallo permanente (4xx, un render que lanza) falla de una vez.
/// Reintentar tras un timeout, un 502 o un 504 puede duplicar el correo: el proveedor pudo haberlo aceptado antes de
/// fallar y Infobip no recibe una clave de idempotencia. Se prefiere un correo duplicado a uno perdido.
///
/// Spec 2026-12-09 §2.6 (Q8): un mensaje cuyo payload trae el <c>tenantId</c> de una empresa con la eliminación pedida se da
/// por procesado sin correo ni notificación, antes de <see cref="DeliverAsync"/>. Se pregunta sin caché.
/// </summary>
internal abstract partial class OutboxDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    ILogger logger)
{
    internal const int BatchSize = 20;

    /// <summary>Reclamos sin terminar que se toleran. El siguiente registra la notificación como
    /// fallida y no envía. Con <see cref="Leases"/> el cuarto intento llega unos 22 min después del primero (spec
    /// 2026-12-11): la curva y los cuatro intentos de <c>ExportJob</c>; un correo con más atraso ya no sirve.</summary>
    internal const int MaxAttempts = 4;

    internal const string AttemptsExhaustedReason = "delivery_attempts_exhausted";

    /// <summary>Costo en reposo contra una base compartida: nadie espera un correo de forma interactiva, y
    /// unos segundos más en un correo son invisibles.</summary>
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(15);

    /// <summary>Por encima del timeout del HttpClient de Infobip (30 s), con margen para el render y
    /// el guardado. Si venciera durante un envío, otra réplica retomaría el mensaje.</summary>
    internal static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    /// <summary>El lease del reclamo número n es <c>Leases[n - 1]</c>, y del último en adelante, el último. Además de
    /// proteger al que envía es la espera antes del reintento de un fallo transitorio (spec 2026-12-11, D-3). Todo lease
    /// supera el timeout del HttpClient de Infobip.</summary>
    internal static readonly IReadOnlyList<TimeSpan> Leases = [Lease, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    protected abstract string Consumer { get; }

    protected abstract string EventName { get; }

    protected abstract string TemplateRef { get; }

    /// <summary>El consumidor, para el log del bucle cuando un drenado entero falla.</summary>
    internal string ConsumerName => Consumer;

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Outbox message {MessageId} failed in {Consumer}; it is retried when its lease expires.")]
    private static partial void LogMessageFailed(ILogger logger, Guid messageId, string consumer, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Outbox message {MessageId} hit a transient email failure on attempt {Attempt} in {Consumer}; it is retried when its lease expires.")]
    private static partial void LogTransientSendFailed(
        ILogger logger, Guid messageId, int attempt, string consumer, Exception? exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Outbox message {MessageId} was claimed {Attempts} times by {Consumer} without finishing; it is recorded as failed and not sent.")]
    private static partial void LogAttemptsExhausted(ILogger logger, Guid messageId, int attempts, string consumer);

    /// <summary>
    /// Arma la notificación del mensaje y, si corresponde, manda el correo con
    /// <see cref="SendAsync"/>. Una excepción acá, fuera del envío —un payload ilegible, un
    /// GetEmailAsync que falla—, deja el reclamo vivo: se reintenta al vencer el lease.
    /// </summary>
    protected abstract Task<Notification> DeliverAsync(
        OutboxRecord record, DeliveryContext context, CancellationToken stoppingToken);

    // Lo llama el bucle de NotificationsDeliveryWorker, y las pruebas directo (OutboxDeliveryWorkerTests, vía
    // InternalsVisibleTo). Mismo precedente que ExportJobWorker.DrainAsync. Virtual sólo para que las pruebas del
    // bucle cuenten drenados sin base. Un fallo transitorio del envio (TransientEmailSendException) deja el reclamo vivo y
    // se reintenta al vencer su lease (spec 2026-12-11). Devuelve true si el lote vino lleno: puede haber más (spec 2026-11-13, D-7).
    internal virtual async Task<bool> DrainAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var dbContext = services.GetRequiredService<NotificationsDbContext>();
        var context = new DeliveryContext(
            services.GetRequiredService<IEmailChannel>(),
            services.GetRequiredService<IUserDirectory>(),
            services.GetRequiredService<ITenantDirectory>(),
            services.GetRequiredService<ITenantClock>(),
            services.GetRequiredService<IClock>(),
            dbContext,
            services.GetRequiredService<IUserPreferenceService>());
        var deletionState = services.GetRequiredService<ITenantDeletionState>();

        // Candidatos: sin fila en el inbox, o con una reclamada y sin terminar cuyo lease venció.
        var now = context.Clock.UtcNow;
        var candidates = await dbContext.Outbox
            .AsNoTracking()
            .Where(record => record.EventName == EventName)
            .Where(record => !dbContext.Inbox.Any(entry =>
                entry.Consumer == Consumer
                && entry.MessageId == record.Id
                && (entry.ProcessedAt != null || entry.ClaimedUntil >= now)))
            .OrderBy(record => record.OccurredAt)
            .Take(BatchSize)
            .ToListAsync(stoppingToken);

        foreach (var record in candidates)
        {
            try
            {
                await ProcessAsync(dbContext, context, deletionState, record, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (TransientEmailSendException exception)
            {
                // Un tropiezo pasajero del proveedor: el reclamo queda vivo y el mensaje vuelve al vencer su lease. No es
                // un Error.
                LogTransientSendFailed(logger, record.Id, exception.Attempt, Consumer, exception.InnerException);
            }
            catch (Exception exception)
            {
                // El reclamo queda vivo: al vencer el lease se reintenta, y pasado MaxAttempts se
                // corta. Ya no bloquea al resto del lote.
                LogMessageFailed(logger, record.Id, Consumer, exception);
            }
            finally
            {
                // Un mensaje que falló a mitad no le deja entidades trackeadas al siguiente. Mismo
                // precedente que OrphanUserCleanupWorker.
                dbContext.ChangeTracker.Clear();
            }
        }

        return candidates.Count == BatchSize;
    }

    /// <summary>
    /// Manda el correo y marca la notificación. Un fallo transitorio (<see cref="EmailSendFailures.IsTransient"/>: timeout,
    /// red, 408, 429, 5xx) en un intento que no es el último lanza <see cref="TransientEmailSendException"/>: no se marca
    /// nada, el reclamo queda vivo y el mensaje vuelve cuando vence su lease (spec 2026-12-11). Cualquier otra falla de
    /// envío, o un transitorio en el último intento, deja la notificación en Failed y cierra el mensaje. Un
    /// TaskCanceledException del HttpClient sin apagado entra por acá, en vez de subir y matar el loop. Sólo el apagado
    /// sale sin marcar nada, y el lease devuelve el mensaje a la cola.
    /// </summary>
    protected static async Task SendAsync(
        DeliveryContext context,
        Notification notification,
        Func<EmailMessage> render,
        CancellationToken stoppingToken)
    {
        try
        {
            await context.Channel.SendAsync(render(), stoppingToken);
            notification.MarkSent(context.Clock.UtcNow);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            if (EmailSendFailures.IsTransient(exception) && context.Attempt < MaxAttempts)
            {
                throw new TransientEmailSendException(context.Attempt, exception);
            }

            notification.MarkFailed(exception.Message, context.Clock.UtcNow);
        }
    }

    /// <summary>
    /// Busca el correo del destinatario en <see cref="IUserDirectory"/> y arma la notificación. Sin
    /// correo, la deja <c>Failed</c> con <c>recipient_email_unavailable</c> y no hay nada más que
    /// mandar: quien llama sólo tiene que devolver la notificación tal cual. Con correo, la deja sin
    /// terminar para que el worker siga con su propio chequeo (si lo tiene, como el token de
    /// invitación) y <see cref="SendAsync"/>. Compartido por los cinco workers (spec 2026-09-13, A6):
    /// era el mismo bloque copiado en cada uno.
    /// </summary>
    protected static async Task<(Notification Notification, string? Email)> ResolveRecipientAsync(
        DeliveryContext context, Guid? tenantId, Guid subjectId, string templateRef, CancellationToken stoppingToken)
    {
        var email = await context.UserDirectory.GetEmailAsync(subjectId, stoppingToken);
        var notification = Notification.CreateEmail(
            tenantId, subjectId, email ?? string.Empty, templateRef, context.Clock.UtcNow);

        if (string.IsNullOrWhiteSpace(email))
        {
            notification.MarkFailed("recipient_email_unavailable", context.Clock.UtcNow);
            return (notification, null);
        }

        return (notification, email);
    }

    /// <summary>
    /// El formato con el que se escriben el vencimiento y los conteos del correo: el calendario sale
    /// de <see cref="ITenantClock"/>, que sigue fallando con un tenant que no resuelve (el reclamo
    /// queda vivo y se reintenta, en vez de mandar una hora en UTC), y el patrón de la fecha y los
    /// separadores, de la configuración regional del tenant (spec 2026-10-23, D-R2). Sin esa fila,
    /// el formato colombiano.
    /// </summary>
    protected static async Task<EmailRegionalFormat> ResolveEmailFormatAsync(
        DeliveryContext context, Guid tenantId, CancellationToken stoppingToken)
    {
        var calendar = await context.TenantClock.GetAsync(tenantId, stoppingToken);
        var settings = await context.TenantDirectory.GetRegionalSettingsAsync(
            new TenantId(tenantId), stoppingToken);
        return EmailRegionalFormats.For(calendar.TimeZone, settings);
    }

    /// <summary>
    /// El idioma del correo para un miembro del tenant (spec 2026-11-22, i18n): el que eligió en ese
    /// tenant y, si no eligió, el del tenant. Es la misma regla de <c>/auth/me</c>
    /// (<see cref="SupportedLanguages.Effective"/>), así que el correo y la pantalla no discrepan.
    /// </summary>
    protected static async Task<string> ResolveLanguageAsync(
        DeliveryContext context, Guid tenantId, Guid userId, CancellationToken stoppingToken)
    {
        var chosen = await context.Preferences.GetLanguagesAsync(userId, [tenantId], stoppingToken);
        var settings = await context.TenantDirectory.GetRegionalSettingsAsync(new TenantId(tenantId), stoppingToken);
        return SupportedLanguages.Effective(chosen.GetValueOrDefault(tenantId), settings?.Language);
    }

    private async Task ProcessAsync(
        NotificationsDbContext dbContext,
        DeliveryContext context,
        ITenantDeletionState deletionState,
        OutboxRecord record,
        CancellationToken stoppingToken)
    {
        var attempts = await InboxClaims.TryClaimAsync<NotificationInboxMessage>(
            dbContext, Consumer, record.Id, context.Clock.UtcNow, Leases, stoppingToken);
        if (attempts is null)
        {
            // Otra réplica lo tiene, o ya se procesó.
            return;
        }

        Notification? notification;
        if (attempts > MaxAttempts)
        {
            LogAttemptsExhausted(logger, record.Id, attempts.Value, Consumer);
            // Sin tenant ni destinatario: lo que falla puede ser el payload, así que no se lee.
            notification = Notification.CreateEmail(
                Guid.Empty, Guid.Empty, string.Empty, TemplateRef, context.Clock.UtcNow);
            notification.MarkFailed(AttemptsExhaustedReason, context.Clock.UtcNow);
        }
        else if (PayloadTenantOf(record) is { } tenantId
            && await deletionState.IsDeletionRequestedAsync(tenantId, stoppingToken))
        {
            // Spec 2026-12-09 §2.6 (Q8): la empresa se está eliminando. El mensaje se da por procesado sin correo y sin
            // notificación, igual que en InAppOutboxConsumer.
            notification = null;
        }
        else
        {
            notification = await DeliverAsync(record, context with { Attempt = attempts.Value }, stoppingToken);
        }

        // Notificación y processed_at en un solo SaveChanges. Desde acá el correo ya salió (o el mensaje
        // quedó envenenado), así que el cierre no mira el apagado: si un deploy detiene el pod justo
        // después de enviar y este guardado se corta, el mensaje queda sin terminar y la otra réplica lo
        // vuelve a mandar cuando vence el lease. El timeout de apagado del host lo sigue acotando.
        var entry = await dbContext.Inbox.SingleAsync(
            candidate => candidate.Consumer == Consumer && candidate.MessageId == record.Id,
            CancellationToken.None);
        entry.ProcessedAt = context.Clock.UtcNow;
        if (notification is not null)
        {
            dbContext.Notifications.Add(notification);
            await BeforeSaveAsync(dbContext, notification, CancellationToken.None);
        }

        await dbContext.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>
    /// El <c>tenantId</c> del payload, si lo trae: como guid (los productores de exportaciones, Mayorista) o anidado en
    /// <c>value</c> (Tenancy, el value object serializado). Un payload ilegible devuelve <c>null</c> y lo rechaza
    /// <see cref="DeliverAsync"/>, como siempre; un correo sin empresa (registro, comprador) tampoco tiene guarda.
    /// </summary>
    private static Guid? PayloadTenantOf(OutboxRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(record.PayloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("tenantId", out var tenant))
            {
                return null;
            }

            if (tenant.ValueKind == JsonValueKind.Object && tenant.TryGetProperty("value", out var nested))
            {
                tenant = nested;
            }

            return tenant.ValueKind == JsonValueKind.String && tenant.TryGetGuid(out var tenantId) ? tenantId : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Último paso antes del guardado de la notificación y el processed_at: lo que se cambie acá en el
    /// change tracker entra en el mismo SaveChanges. Por defecto no hace nada.
    /// </summary>
    protected virtual Task BeforeSaveAsync(
        NotificationsDbContext dbContext, Notification notification, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

/// <summary>Lo que un worker concreto necesita para armar y mandar su correo, resuelto en el scope del
/// tick. <paramref name="Database"/> es el mismo contexto del reclamo y del guardado: sólo para leer
/// antes de enviar (los correos del comprador miran si la cuenta ya se borró).</summary>
internal sealed record DeliveryContext(
    IEmailChannel Channel,
    IUserDirectory UserDirectory,
    ITenantDirectory TenantDirectory,
    ITenantClock TenantClock,
    IClock Clock,
    NotificationsDbContext Database,
    IUserPreferenceService Preferences)
{
    /// <summary>El número de este reclamo (1 el primero). Lo fija <c>ProcessAsync</c> antes de <c>DeliverAsync</c>; en
    /// el último intento un fallo transitorio ya no se reintenta.</summary>
    public int Attempt { get; init; } = 1;
}
