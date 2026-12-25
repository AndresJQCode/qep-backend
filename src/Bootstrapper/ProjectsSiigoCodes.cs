using Microsoft.EntityFrameworkCore;
using Modules.Projects.Application;
using Modules.Siigo.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// El código de producto de Siigo de cada variante (spec 2026-12-15): SQL crudo sobre <c>siigo.variant_links</c> por nombre, porque los
/// <c>DbSet</c> de <c>SiigoDbContext</c> son internos y Projects no ve Siigo. Renombrar <c>tenant_id</c>, <c>variant_id</c>,
/// <c>siigo_product_code</c> o <c>linked_at</c> compila y deja el listado de tipos de servicio en 500 (<c>42703</c>); lo amarra
/// <c>ServiceTypesApiTests.TheSiigoCodeComesFromTheMostRecentVariantLinkWithTheInvoicingModuleOn</c>. Un tenant puede tener varias conexiones
/// (una por compañía): con la variante vinculada en más de una, gana el vínculo más reciente. El módulo <c>invoicing</c> apagado no se
/// consulta acá: <c>ServiceTypeComposer</c> ya no llama al adaptador.
/// </summary>
internal sealed class ProjectsSiigoCodes(SiigoDbContext dbContext) : IProjectsSiigoCodes
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(
        Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken)
    {
        if (variantIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = variantIds.ToArray();
        var rows = await dbContext.Database
            .SqlQuery<SiigoCodeRow>(
                $"""
                 SELECT DISTINCT ON (variant_id) variant_id AS "VariantId", siigo_product_code AS "Code"
                 FROM siigo.variant_links
                 WHERE tenant_id = {tenantId} AND variant_id = ANY({ids})
                 ORDER BY variant_id, linked_at DESC
                 """)
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.VariantId, row => row.Code);
    }

    private sealed record SiigoCodeRow(Guid VariantId, string Code);
}
