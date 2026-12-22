using System.Text.RegularExpressions;

namespace ArchitectureTests;

/// <summary>
/// Tarjeta 594: el ciclo de un worker periódico (primer tick, intervalo, parada, errores y métrica) se escribe una sola vez, en
/// <c>BuildingBlocks.Application.PeriodicLoop</c>. Es un trinquete, como <see cref="IfMatchConsolidationTests"/>: la lista encontrada en
/// <c>src/</c> (todo, salvo <c>PeriodicLoop.cs</c>) tiene que ser <b>igual</b> a la permitida, así que un archivo nuevo con su propio
/// ciclo rompe <see cref="OnlyListedFilesWriteTheirOwnPeriodicLoop"/> y uno ya migrado también, hasta sacarlo de «por migrar».
/// <para>La permitida tiene dos partes: <see cref="PendingMigration"/> (termina vacía; nada se pasa a la otra para no migrarlo) y
/// <see cref="Permanent"/>, cada uno con su motivo.</para>
/// </summary>
public sealed class PeriodicWorkerLoopTests
{
    // Una firma por cada forma de escribir el propio ciclo. La del Task.Delay sólo vale en un archivo que nombre BackgroundService: en el
    // resto de src/ es una espera común.
    private static readonly Signature[] Signatures =
    [
        new("new PeriodicTimer(", text => Regex.IsMatch(text, @"new\s+PeriodicTimer\s*\(", RegexOptions.CultureInvariant)),
        new("PeriodicTimer x = new(", text => Regex.IsMatch(text, @"PeriodicTimer\s+\w+\s*=\s*new\s*\(", RegexOptions.CultureInvariant)),
        new("Task.Delay( in a BackgroundService", text =>
            Regex.IsMatch(text, @"Task\s*\.\s*Delay\s*\(", RegexOptions.CultureInvariant)
            && text.Contains("BackgroundService", StringComparison.Ordinal)),
        new("new Timer(", text => Regex.IsMatch(text, @"new\s+(System\.Threading\.)?Timer\s*\(", RegexOptions.CultureInvariant)),
        new("Timers.Timer", text => Regex.IsMatch(text, @"\bTimers\s*\.\s*Timer\b", RegexOptions.CultureInvariant)),
    ];

    // Una firma por forma de esquivar el ciclo común: si una deja de atraparla, esta prueba lo dice sin depender de un archivo de src/.
    [Theory]
    [InlineData("using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));")]
    [InlineData("using var timer = new  PeriodicTimer (TimeSpan.FromMinutes(1));")]
    [InlineData("using PeriodicTimer timer = new(TimeSpan.FromMinutes(1));")]
    [InlineData("class W : BackgroundService { async Task Run(CancellationToken ct) { await Task.Delay(1000, ct); } }")]
    [InlineData("class W : BackgroundService { async Task Run(CancellationToken ct) { await Task . Delay (1000, ct); } }")]
    [InlineData("var timer = new Timer(Tick, null, 0, 1000);")]
    [InlineData("var timer = new System.Threading.Timer(Tick, null, 0, 1000);")]
    [InlineData("var timer = new System.Timers.Timer(1000);")]
    public void EverySignatureCatchesItsForm(string source) =>
        Assert.Contains(Signatures, signature => signature.Matches(source));

    // Lo que no es un ciclo propio no cuenta: el ciclo común, una espera común fuera de un worker y un tipo que sólo se llama parecido.
    [Theory]
    [InlineData("await PeriodicLoop.RunAsync(schedule, tick, onFailure, stoppingToken);")]
    [InlineData("class Retry { async Task Run(CancellationToken ct) { await Task.Delay(1000, ct); } }")]
    [InlineData("var entry = new TimerEntry(1);")]
    public void AnythingElseIsNotAnOwnLoop(string source) =>
        Assert.DoesNotContain(Signatures, signature => signature.Matches(source));

    // El único archivo que puede escribir el ciclo: el común, en BuildingBlocks.Application. Todo lo demás de src/ cuenta, BuildingBlocks incluido.
    private const string CommonLoop = "PeriodicLoop.cs";

    // Por migrar: los archivos que hoy escriben su propio ciclo. Cada tanda de la migración saca los suyos, y termina vacía.
    private static readonly string[] PendingMigration =
    [
        "src/Bootstrapper/Observability/QueueSamplerWorker.cs",
        "src/Bootstrapper/Realtime/RealtimePresenceSweeper.cs",
        "src/Bootstrapper/Valkey/Presence/AppPresenceHeartbeatWorker.cs",
        "src/Bootstrapper/Valkey/Presence/PresenceHeartbeatWorker.cs",
        "src/Modules/Ai/Modules.Ai.Infrastructure/AiInboxWorker.cs",
        "src/Modules/Ai/Modules.Ai.Infrastructure/AiModelWorker.cs",
        "src/Modules/ApiAccess/Modules.ApiAccess.Infrastructure/ApiKeyRequestPurgeWorker.cs",
        "src/Modules/Automations/Modules.Automations.Infrastructure/Engine/AutomationInboxWorker.cs",
        "src/Modules/Buyers/Modules.Buyers.Infrastructure/BuyerHousekeepingWorker.cs",
        "src/Modules/Hr/Modules.Hr.Infrastructure/Reminders/HrMedicalExamsReminderWorker.cs",
        "src/Modules/Integrations/Modules.Integrations.Infrastructure/Meta/InstagramTokenRefreshWorker.cs",
        "src/Modules/Integrations/Modules.Integrations.Infrastructure/SecretProtection/ConnectionSecretRekeyWorker.cs",
        "src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyInstallSweeper.cs",
        "src/Modules/Integrations/Modules.Integrations.Infrastructure/Shopify/ShopifyTokenRefreshWorker.cs",
        "src/Modules/Loans/Modules.Loans.Infrastructure/Generation/LoansGenerationWorker.cs",
        "src/Modules/Messaging/Modules.Messaging.Infrastructure/CustomerDeletion/CustomerMediaPurgeWorker.cs",
        "src/Modules/Messaging/Modules.Messaging.Infrastructure/HistorySync/HistorySyncRequestWorker.cs",
        "src/Modules/Messaging/Modules.Messaging.Infrastructure/Webhook/WebhookPurgeWorker.cs",
        "src/Modules/Notifications/Modules.Notifications.Infrastructure/HrBirthdays/HrBirthdayDeliveryWorker.cs",
        "src/Modules/Notifications/Modules.Notifications.Infrastructure/InApp/InAppNotificationRetentionWorker.cs",
        "src/Modules/Notifications/Modules.Notifications.Infrastructure/TaskNotices/TaskNoticeEscalationWorker.cs",
        "src/Modules/Platform/Modules.Platform.Infrastructure/Retention/RequestFailurePurgeWorker.cs",
        "src/Modules/Projects/Modules.Projects.Infrastructure/ProjectsTimerRunningLongWorker.cs",
        "src/Modules/Quotations/Modules.Quotations.Infrastructure/Expiration/QuotationExpirationWorker.cs",
        "src/Modules/Quotations/Modules.Quotations.Infrastructure/Retention/OrderBrowserIpPurgeWorker.cs",
        "src/Modules/Scheduling/Modules.Scheduling.Infrastructure/Reminders/AppointmentReminderWorker.cs",
        "src/Modules/ServiceContracts/Modules.ServiceContracts.Infrastructure/Reminders/ServiceContractsReminderWorker.cs",
        "src/Modules/Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyCityCorrectionWorker.cs",
        "src/Modules/Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyOrderPushWorker.cs",
        "src/Modules/Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyReconcileWorker.cs",
        "src/Modules/Shopify/Modules.Shopify.Infrastructure/Workers/ShopifyWebhookDeliveryPurgeWorker.cs",
        "src/Modules/Storage/Modules.Storage.Infrastructure/ObjectStorage/StagingCleanupWorker.cs",
        "src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofMoveWorker.cs",
        "src/Modules/Storage/Modules.Storage.Infrastructure/PaymentProofs/PaymentProofOrphanCleanupWorker.cs",
        "src/Modules/Storage/Modules.Storage.Infrastructure/ProductImages/ProductImageReleaseWorker.cs",
        "src/Modules/Storage/Modules.Storage.Infrastructure/UnreferencedFiles/UnreferencedFileSweepWorker.cs",
        "src/Modules/Support/Modules.Support.Infrastructure/SupportAutoCloseWorker.cs",
        "src/Modules/Support/Modules.Support.Infrastructure/SupportThreadFollowWorker.cs",
        "src/Modules/Support/Modules.Support.Infrastructure/SupportUnassignedAlertWorker.cs",
        "src/Modules/Tenancy/Modules.Tenancy.Infrastructure/TenantDeletionWorker.cs",
        "src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WmsHousekeepingWorker.cs",
        "src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WorkerLoop.cs",
    ];

    // Permanentes: archivos con un Task.Delay que no es el ciclo de un periódico. Cada uno dice por qué se queda.
    private static readonly Dictionary<string, string> Permanent = new(StringComparer.Ordinal)
    {
        ["src/Bootstrapper/Realtime/RealtimeEventsListener.cs"] =
            "No es periódico: un LISTEN de Postgres. Su Task.Delay es la espera para reconectar tras perder la conexión.",
        ["src/Modules/Messaging/Modules.Messaging.Infrastructure/Realtime/MessagingEventsListener.cs"] =
            "No es periódico: un LISTEN de Postgres. Su Task.Delay es la espera para reconectar tras perder la conexión.",
        ["src/Modules/Messaging/Modules.Messaging.Infrastructure/Campaigns/CampaignDispatchWorker.cs"] =
            "Espera un timbre con DoorbellPolling, que ya es su ciclo común. Su Task.Delay es la pausa entre lotes de una campaña, no un intervalo.",
        ["src/Modules/Wms/Modules.Wms.Infrastructure/Messaging/WmsInventoryEventsWorker.cs"] =
            "Espera un timbre con DoorbellPolling, que ya es su ciclo común. Su Task.Delay es la espera de arranque antes de entrar al timbre.",
        ["src/Modules/Wms/Modules.Wms.Infrastructure/Workers/OperatorSignalSweeper.cs"] =
            "Espera un timbre con DoorbellPolling, que ya es su ciclo común. Su Task.Delay es la espera de arranque antes de entrar al timbre.",
        ["src/Modules/Wms/Modules.Wms.Infrastructure/Workers/WmsAssignmentWorker.cs"] =
            "Espera un timbre con DoorbellPolling, que ya es su ciclo común. Su Task.Delay es la espera de arranque antes de entrar al timbre.",
    };

    [Fact]
    public void OnlyListedFilesWriteTheirOwnPeriodicLoop()
    {
        var root = RepositoryRoot();
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !string.Equals(Path.GetFileName(path), CommonLoop, StringComparison.OrdinalIgnoreCase))
            .Where(path => !IsBuildOutput(path))
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return Signatures.Any(signature => signature.Matches(text));
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

        var allowed = PendingMigration.Concat(Permanent.Keys).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(allowed, found);
    }

    // Un archivo no está en las dos partes a la vez, y cada permanente dice por qué: pasar uno a «permanentes» para no migrarlo es el atajo.
    [Fact]
    public void EveryPermanentFileSaysWhyAndNoneIsAlsoPending()
    {
        var withoutReason = Permanent
            .Where(entry => string.IsNullOrWhiteSpace(entry.Value) || entry.Value.StartsWith("Pendiente", StringComparison.Ordinal))
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(withoutReason);
        Assert.Empty(PendingMigration.Intersect(Permanent.Keys, StringComparer.Ordinal));
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    // La raíz del repositorio es donde está la solución, subiendo desde el binario de la prueba.
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Backend.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException($"No se encontró Backend.slnx subiendo desde {AppContext.BaseDirectory}.");
    }

    private sealed record Signature(string Name, Func<string, bool> Matches);
}
