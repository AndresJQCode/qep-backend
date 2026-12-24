using Microsoft.EntityFrameworkCore;
using Modules.Companies.Application;
using Modules.Companies.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Bootstrapper;

/// <summary>
/// Quotations, Store, Wholesale, Shopify, Siigo, Payroll, Projects y Ai → Companies (puerto <see cref="ICompanyUsage"/>), sólo lectura
/// (spec 2026-12-11). Companies no referencia a esos módulos (<c>CompaniesLayerTests</c>), así que el composition root lee sus tablas
/// por nombre de columna sobre la conexión del <see cref="CompaniesDbContext"/> de la petición: el borrado la corre dos veces, antes de
/// abrir su transacción y otra vez dentro de ella, ya con el candado exclusivo <c>CompanyReferenceLock</c>, como
/// <see cref="SupplierPurchaseOrders"/>. Cuentan todos los estados (cotizaciones anuladas, pedidos entregados, versiones viejas de
/// un agente): son el historial que no puede quedar colgando.
///
/// **Sólo las tablas sin llave foránea.** Las que la tienen (<c>pos.cash_sessions</c>, <c>hr.*</c>, <c>payroll.company_settings</c>,
/// <c>payroll.periods</c>, <c>payroll.vacations</c>, <c>payroll.absences</c>, <c>support.form_versions</c>) ya las frena PostgreSQL y
/// <c>CompaniesUnitOfWork</c> traduce la violación a <c>companies.company.in_use</c>, también en la carrera. Las de esta consulta no
/// tienen esa red: la carrera entre la consulta y el commit la cierra el candado, que toma el compartido cada escritor de esas
/// tablas en su unidad de trabajo (<c>.claude/rules/companies.md</c>). La excepción es el jsonb de <c>ai</c>: su escritor no toma el
/// candado y ahí la consulta es la única red.
///
/// **Acoplamiento.** Tabla y columna por nombre (todas con <c>tenant_id</c> propio, sin join):
/// <c>quotations.quotations.billing_company_id</c>, <c>quotations.orders.billing_company_id</c>,
/// <c>store.store_currencies.billing_company_id</c>, <c>wholesale.distributors.billing_company_id</c>,
/// <c>shopify.stores.billing_company_id</c>, <c>siigo.settings.company_id</c>,
/// <c>invoicing.company_providers.company_id</c> (sólo las filas con <c>connection_id</c>; una «Sin proveedor» no cuenta),
/// <c>payroll.concepts.company_id</c>,
/// <c>payroll.recurring_concepts.company_id</c>, <c>projects.project_billing_settings.billing_company_id</c>,
/// <c>projects.project_charges.billing_company_id</c> y, dentro del jsonb, <c>quotationDraft.billingAccount.companyId</c> de
/// <c>ai.agents.draft_config</c> y de <c>ai.agent_versions.config</c> (<c>AgentConfig.ToJson</c>, camelCase). Renombrar una columna
/// allá compila y rompe esta consulta en ejecución con <c>42703 undefined_column</c>: las amarran <c>CompanyUsageCheckerTests</c>
/// (réplica a mano, tabla por tabla) y <c>CompanyDeletionApiTests.TheRealUsageCheckerRunsAgainstTheMigratedSchema</c> (esquema migrado).
/// </summary>
internal sealed class CompanyUsageChecker(CompaniesDbContext companies) : ICompanyUsage
{
    // Constante de esta clase, nunca entrada; el tenant y la compañía viajan como parámetros tipados. El id del jsonb se compara como
    // texto: es como lo serializa AgentConfig (Guid en formato D, minúscula) y un texto raro no puede romper un cast.
    private const string UsageSql = """
        SELECT EXISTS (
            SELECT 1 FROM quotations.quotations WHERE tenant_id = @tenant_id AND deleted_at IS NULL AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM quotations.orders WHERE tenant_id = @tenant_id AND deleted_at IS NULL AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM store.store_currencies WHERE tenant_id = @tenant_id AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM wholesale.distributors WHERE tenant_id = @tenant_id AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM shopify.stores WHERE tenant_id = @tenant_id AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM siigo.settings WHERE tenant_id = @tenant_id AND company_id = @company_id
            UNION ALL
            SELECT 1 FROM invoicing.company_providers
                WHERE tenant_id = @tenant_id AND company_id = @company_id AND connection_id IS NOT NULL
            UNION ALL
            SELECT 1 FROM payroll.concepts WHERE tenant_id = @tenant_id AND company_id = @company_id
            UNION ALL
            SELECT 1 FROM payroll.recurring_concepts WHERE tenant_id = @tenant_id AND company_id = @company_id
            UNION ALL
            SELECT 1 FROM projects.project_billing_settings WHERE tenant_id = @tenant_id AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM projects.project_charges WHERE tenant_id = @tenant_id AND billing_company_id = @company_id
            UNION ALL
            SELECT 1 FROM ai.agents
                WHERE tenant_id = @tenant_id
                  AND draft_config -> 'quotationDraft' -> 'billingAccount' ->> 'companyId' = @company_text
            UNION ALL
            SELECT 1 FROM ai.agent_versions
                WHERE tenant_id = @tenant_id
                  AND config -> 'quotationDraft' -> 'billingAccount' ->> 'companyId' = @company_text
        ) AS "Value"
        """;

    public async Task<bool> IsUsedAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        var rows = await companies.Database.SqlQueryRaw<bool>(
            UsageSql,
            new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId },
            new NpgsqlParameter("company_id", NpgsqlDbType.Uuid) { Value = companyId },
            new NpgsqlParameter("company_text", NpgsqlDbType.Text) { Value = companyId.ToString() })
            .ToListAsync(cancellationToken);
        return rows.Single();
    }
}
