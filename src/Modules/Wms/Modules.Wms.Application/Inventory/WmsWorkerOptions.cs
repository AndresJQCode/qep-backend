using System.ComponentModel.DataAnnotations;

namespace Modules.Wms.Application;

/// <summary>La sección <c>Wms:Workers</c> de appsettings. Se valida al arrancar (<c>ValidateOnStart</c>): un cero o un negativo
/// pararía el temporizador o lo dejaría girando.</summary>
public sealed class WmsWorkerOptions
{
    public const string SectionName = "Wms:Workers";

    /// <summary>Espera antes de la primera pasada de los workers del libro (publicador, conciliación, particiones) y del barrido de
    /// tareas. Misma razón que <see cref="HousekeepingStartupSeconds"/>: con un intervalo largo y un despliegue por commit, el pod se
    /// reiniciaría antes de que el temporizador cumpliera.</summary>
    [Range(0, 3600)]
    public int WorkerStartupSeconds { get; init; } = 30;

    [Range(1, 3600)]
    public int BalanceChangePublishSeconds { get; init; } = 10;

    [Range(0, 23)]
    public int ReconciliationHourUtc { get; init; } = 3;

    // Hasta una hora: con un barrido más largo podría saltarse la hora objetivo entera y no correr nunca.
    [Range(1, 60)]
    public int ReconciliationSweepMinutes { get; init; } = 30;

    [Range(1, 168)]
    public int PartitionSweepHours { get; init; } = 24;

    [Range(1, 168)]
    public int HousekeepingHours { get; init; } = 24;

    /// <summary>Espera antes de la primera limpieza. Sin ella, con un intervalo de 24 h y un despliegue por día, el pod se reiniciaría
    /// antes de que el temporizador cumpliera y la limpieza no correría nunca.</summary>
    [Range(0, 3600)]
    public int HousekeepingStartupSeconds { get; init; } = 60;

    /// <summary>S13: una sesión offline dura como máximo 30 días; los 15 de margen cubren el reintento tardío. Un evento más viejo ya
    /// lo rechazó la ventana de <c>occurredAt</c> (S12).</summary>
    [Range(30, 3650)]
    public int ReceiptRetentionDays { get; init; } = 45;

    /// <summary>Tarjeta gXTzsqKn, caso 2: cuántos saldos en cero borra la limpieza por sentencia. Cada lote toma sus filas con
    /// <c>FOR UPDATE SKIP LOCKED</c>, así que ni retiene miles de candados ni espera al ledger.</summary>
    [Range(1, 50_000)]
    public int HousekeepingBalanceBatchSize { get; init; } = 1_000;

    [Range(1, 1440)]
    public int PreviewRetentionMinutes { get; init; } = 30;

    /// <summary>Cada cuánto vuelven al pool las tareas con el lease vencido: es lo más que se alarga un reclamo abandonado.</summary>
    [Range(10, 600)]
    public int TaskLeaseSweepSeconds { get; init; } = 60;

    /// <summary>Spec 2026-11-30 §6.3 (R3): cada cuánto corre el barrido de «Sin señal» cuando no hay timbres (área de Valkey apagada). Con
    /// timbres espera hasta la red de su cola (15 s) o el próximo vencimiento. El umbral (10 min por defecto) es del tenant, no de aquí.</summary>
    [Range(5, 600)]
    public int OperatorSignalSweepSeconds { get; init; } = 15;

    /// <summary>Spec 2026-11-30 §5.4 (R4): cada cuánto mira el motor de asignación cuando no hay timbres. Con timbres despierta con cada
    /// <c>wms.assignment_wakeups</c> que se escribe, o con la red de su cola (15 s), o con la oferta que vence primero.</summary>
    [Range(5, 600)]
    public int AssignmentEngineSeconds { get; init; } = 15;
}
