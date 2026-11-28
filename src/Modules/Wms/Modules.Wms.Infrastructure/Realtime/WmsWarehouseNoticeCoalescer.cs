using BuildingBlocks.Application.Realtime;
using Microsoft.Extensions.Logging;
using Modules.Wms.Application;

namespace Modules.Wms.Infrastructure.Realtime;

/// <summary>
/// Spec 2026-11-28 §4.3: agrupa en ráfaga el <c>wmsWarehouseTasksChanged</c> de cada bodega. La primera señal sale de inmediato; las que
/// llegan dentro de la ventana (1 s por defecto) se funden en una sola al cerrarla, y si llegó alguna se abre otra ventana, así que una
/// ráfaga sostenida no pasa de un evento por ventana. Es estado <b>por pod</b> y por diseño: con N pods el peor caso son N eventos por
/// ventana, y el evento es idempotente (la pantalla vuelve a pedir el tablero). Singleton: lo comparten todas las unidades de trabajo.
/// Nunca lanza hacia quien señala: una publicación que falla se registra con ids y se pierde (el tablero relee al reconectar).
/// </summary>
internal sealed partial class WmsWarehouseNoticeCoalescer : IDisposable
{
    internal const string EventName = "wmsWarehouseTasksChanged";

    internal static readonly TimeSpan DefaultWindow = TimeSpan.FromSeconds(1);

    private readonly IRealtimePublisher _publisher;
    private readonly ILogger<WmsWarehouseNoticeCoalescer> _logger;
    private readonly TimeProvider _time;
    private readonly TimeSpan _window;
    private readonly object _gate = new();
    private readonly Dictionary<(Guid TenantId, Guid WarehouseId), Window> _windows = [];
    private bool _disposed;

    public WmsWarehouseNoticeCoalescer(IRealtimePublisher publisher, ILogger<WmsWarehouseNoticeCoalescer> logger)
        : this(publisher, logger, TimeProvider.System, DefaultWindow)
    {
    }

    internal WmsWarehouseNoticeCoalescer(
        IRealtimePublisher publisher, ILogger<WmsWarehouseNoticeCoalescer> logger, TimeProvider time, TimeSpan window)
    {
        _publisher = publisher;
        _logger = logger;
        _time = time;
        _window = window;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Wms warehouse notice for tenant {TenantId} warehouse {WarehouseId} was not published.")]
    private static partial void LogPublishFailed(ILogger logger, Guid tenantId, Guid warehouseId, Exception exception);

    /// <summary>Sale ya si la bodega no tiene ventana abierta; si la tiene, queda pendiente hasta que cierre.</summary>
    public void Notify(Guid tenantId, Guid warehouseId)
    {
        var key = (tenantId, warehouseId);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_windows.TryGetValue(key, out var open))
            {
                open.Pending = true;
                return;
            }

            _windows[key] = StartWindow(key);
        }

        // Fuera del lock: publicar es E/S y no debe serializar a las demás bodegas.
        _ = PublishAsync(tenantId, warehouseId);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var open in _windows.Values)
            {
                open.Timer.Dispose();
            }

            _windows.Clear();
        }
    }

    private Window StartWindow((Guid TenantId, Guid WarehouseId) key)
    {
        var window = new Window();
        // Un solo disparo: al cerrar decide si abre otra ventana. El estado del temporizador es la ventana misma.
        window.Timer = _time.CreateTimer(_ => Close(key, window), null, _window, Timeout.InfiniteTimeSpan);
        return window;
    }

    private void Close((Guid TenantId, Guid WarehouseId) key, Window closing)
    {
        bool publish;
        lock (_gate)
        {
            if (_disposed || !_windows.TryGetValue(key, out var current) || !ReferenceEquals(current, closing))
            {
                return;
            }

            closing.Timer.Dispose();
            publish = closing.Pending;
            if (publish)
            {
                _windows[key] = StartWindow(key);
            }
            else
            {
                _windows.Remove(key);
            }
        }

        if (publish)
        {
            _ = PublishAsync(key.TenantId, key.WarehouseId);
        }
    }

    private async Task PublishAsync(Guid tenantId, Guid warehouseId)
    {
        try
        {
            await _publisher.PublishAsync(
                tenantId, WmsRealtimeTopics.WarehouseOf(warehouseId), EventName, new { warehouseId }, CancellationToken.None);
        }
        catch (Exception exception)
        {
            LogPublishFailed(_logger, tenantId, warehouseId, exception);
        }
    }

    private sealed class Window
    {
        public ITimer Timer { get; set; } = null!;

        public bool Pending { get; set; }
    }
}
