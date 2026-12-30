namespace Modules.Pos.Application.Restaurant;

/// <summary>
/// Excluir una categoría excluye también a todas sus descendientes (spec 909), como el filtro por categoría de
/// <c>/restaurant/products</c>. Se expande al leer, no al guardar: una hija creada después queda excluida igual.
/// </summary>
internal static class KitchenExclusions
{
    public static IReadOnlySet<Guid> Expand(IReadOnlyCollection<Guid> excluded, IReadOnlyList<PosCategoryNode> nodes)
    {
        var children = nodes.Where(node => node.ParentId is not null)
            .ToLookup(node => node.ParentId!.Value, node => node.Id);
        var expanded = new HashSet<Guid>(excluded);
        var pending = new Stack<Guid>(expanded);
        while (pending.TryPop(out var id))
        {
            // El propio conjunto corta un ciclo, que el dominio no permite crear.
            foreach (var child in children[id])
            {
                if (expanded.Add(child))
                {
                    pending.Push(child);
                }
            }
        }

        return expanded;
    }
}
