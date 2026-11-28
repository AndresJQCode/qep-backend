namespace Modules.Wms.Application;

/// <summary>Los nombres de quienes hicieron los movimientos de una página. Un id sin nombre (la membresía ya no resuelve) se muestra como
/// «Sin nombre» y <see cref="Guid.Empty"/>, el actor del sistema, como «Sistema»: los mismos textos que las novedades.</summary>
public sealed class MovementActorNamer(IWmsMemberDirectory members)
{
    private const string UnknownName = "Sin nombre";
    private const string SystemName = "Sistema";

    /// <summary>Una sola lectura del directorio por página; sin nadie que nombrar no lo toca.</summary>
    public async Task<MovementActorNames> LoadAsync(Guid tenantId, IEnumerable<Guid> actorIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actorIds);

        var ids = actorIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var names = ids.Count == 0
            ? new Dictionary<Guid, string>()
            : await members.FindNamesAsync(tenantId, ids, cancellationToken);
        return new MovementActorNames(names, UnknownName, SystemName);
    }
}

public sealed class MovementActorNames(IReadOnlyDictionary<Guid, string> names, string unknownName, string systemName)
{
    public string NameOf(Guid actorId) =>
        actorId == Guid.Empty ? systemName : names.GetValueOrDefault(actorId) ?? unknownName;
}
