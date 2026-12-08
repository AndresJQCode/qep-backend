using Modules.Wms.Domain.Shifts;

namespace Modules.Wms.Application;

/// <summary>La hora pico de un día: sus instantes, el máximo de viajes a la vez (todos y los que llevan equipo) y las unidades que
/// llegan a clasificar dentro de ella.</summary>
internal sealed record SimulationPeak(DateTimeOffset Start, DateTimeOffset End, int Trips, int EquipmentTrips, int SortingUnits);

/// <summary>
/// La hora pico de un día simulado (spec 2026-12-07 de la simulación §2.6), puro. Cada viaje ocupa
/// <c>[ReadyAt, ReadyAt + BusyMinutes)</c>: la <b>demanda</b>, como si nadie esperara. Con la cola del simulador los viajes a la vez nunca
/// pasarían de los operarios que hay y no se sabría que faltan (DV-13). Se recorren las horas locales del día y gana la de más viajes a
/// la vez; en empate, la más temprana.
/// </summary>
internal static class SimulationPeakHour
{
    public static SimulationPeak? Find(DateOnly day, IReadOnlyList<SimulationTrip> trips, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(trips);
        ArgumentNullException.ThrowIfNull(zone);

        var all = new Sweep(trips);
        var withEquipment = new Sweep([.. trips.Where(trip => trip.EquipmentId is not null)]);

        SimulationPeak? peak = null;
        for (var hour = 0; hour < 24; hour++)
        {
            var start = ShiftScheduleCalculator.ToUtc(day, new TimeOnly(hour, 0), zone);
            var end = hour < 23
                ? ShiftScheduleCalculator.ToUtc(day, new TimeOnly(hour + 1, 0), zone)
                : ShiftScheduleCalculator.ToUtc(day.AddDays(1), TimeOnly.MinValue, zone);
            // La hora que el cambio de horario se salta no dura nada.
            if (end <= start)
            {
                continue;
            }

            var atOnce = all.MaxBetween(start, end);
            var equipped = withEquipment.MaxBetween(start, end);
            if (atOnce > (peak?.Trips ?? 0))
            {
                var units = trips
                    .Where(trip => trip.ReadyAt + WarehouseSimulator.Minutes(trip.PickingMinutes) is var picked
                        && picked >= start
                        && picked < end)
                    .Sum(trip => trip.Units);
                peak = new SimulationPeak(start, end, atOnce, equipped, units);
            }
        }

        return peak;
    }

    /// <summary>Barrido de los inicios y fines ordenados. Se le piden las horas en orden: avanza una sola vez por la lista.</summary>
    private sealed class Sweep
    {
        private readonly List<(DateTimeOffset At, int Change)> _events;
        private int _next;
        private int _open;

        public Sweep(IReadOnlyList<SimulationTrip> trips) =>
            // En el mismo instante primero los fines: el intervalo es abierto por la derecha.
            _events = [.. trips
                .SelectMany(trip => new[]
                {
                    (At: trip.ReadyAt, Change: 1),
                    (At: trip.ReadyAt + WarehouseSimulator.Minutes(trip.BusyMinutes), Change: -1),
                })
                .OrderBy(item => item.At)
                .ThenBy(item => item.Change)];

        public int MaxBetween(DateTimeOffset start, DateTimeOffset end)
        {
            while (_next < _events.Count && _events[_next].At <= start)
            {
                _open += _events[_next++].Change;
            }

            var max = _open;
            while (_next < _events.Count && _events[_next].At < end)
            {
                _open += _events[_next++].Change;
                max = Math.Max(max, _open);
            }

            return max;
        }
    }
}
