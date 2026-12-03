namespace Modules.Payroll.Domain;

/// <summary>
/// En qué quincenas de cada mes se aplica un concepto recurrente. <c>EveryHalf</c> es el primer miembro a propósito: es el valor por
/// defecto del CLR y el de la columna, así que un recurrente anterior a la frecuencia sigue pagándose en las dos.
/// </summary>
public enum RecurringFrequency
{
    EveryHalf,
    FirstHalf,
    SecondHalf,
}
