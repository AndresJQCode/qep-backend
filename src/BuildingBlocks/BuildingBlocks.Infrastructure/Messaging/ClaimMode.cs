namespace BuildingBlocks.Infrastructure.Messaging;

/// <summary>Cómo un <see cref="ClaimedOutboxConsumer{TContext, TInbox, TRecord}"/> dura el reclamo y marca terminado un mensaje.</summary>
public enum ClaimMode
{
    /// <summary>
    /// El reclamo número n dura <c>curva[min(n, largo) - 1]</c>, y esa duración es también la espera antes del reintento: tras una falla
    /// no se reprograma nada. Marcar terminado es la entidad rastreada con <c>ProcessedAt = ahora</c>, que guarda quien llama en la
    /// misma transacción que su efecto. Existe para migrar los módulos que ya funcionan así sin cambiar su comportamiento observable;
    /// sale cuando el último pase a <see cref="FixedLease"/>.
    /// </summary>
    CurveLease,

    /// <summary>
    /// La semántica canónica: el reclamo dura <see cref="ClaimedOutboxOptions.ClaimLease"/> (más que cualquier transacción normal), y
    /// tras una falla el mensaje se reprograma con la curva. Marcar terminado es condicional (<c>UPDATE … WHERE processed_at IS NULL</c>)
    /// y exige la transacción de quien llama: si otra réplica ya lo terminó, lanza y la transacción entera se deshace.
    /// </summary>
    FixedLease,
}
