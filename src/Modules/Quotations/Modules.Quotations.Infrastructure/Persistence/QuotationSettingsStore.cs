using Microsoft.EntityFrameworkCore;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.Infrastructure.Persistence;

internal sealed class QuotationSettingsStore(QuotationsDbContext dbContext) : IQuotationSettingsStore
{
    private static readonly IReadOnlyDictionary<string, decimal> NoTotals =
        new Dictionary<string, decimal>(StringComparer.Ordinal);

    public async Task<QuotationSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await dbContext.TenantQuotationSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(settings => settings.TenantId == tenantId, cancellationToken);
        // No row: a tenant registered after AddQuotationSettings ran (the migration only seeds the
        // tenants that already existed) gets the same values the seed wrote.
        if (row is null)
        {
            return QuotationSettings.Default;
        }

        var totals = await dbContext.TenantMinimumTotals
            .AsNoTracking()
            .Where(total => total.TenantId == tenantId)
            .ToListAsync(cancellationToken);

        // Trim: character(3) pads, and the codes are compared ordinally against Quotation.Currency.
        return new QuotationSettings(
            row.MinimumUnits,
            totals.ToDictionary(total => total.Currency.Trim(), total => total.Amount, StringComparer.Ordinal));
    }

    // Serialized per tenant: the parent row is created if missing (ON CONFLICT waits for, then
    // yields to, a concurrent first save) and locked FOR UPDATE until the caller's transaction
    // ends. Only then are the children read, so the diff runs against the last committed document
    // and the result is exactly this body, never a merge with another save's.
    //
    // Diffed and not delete-all-then-insert: a removed and an added row with the same
    // (tenant_id, currency) key cannot be tracked in one SaveChanges.
    public async Task SaveAsync(Guid tenantId, QuotationSettings settings, CancellationToken cancellationToken)
    {
        // Sin montos de semilla: este documento los reemplaza todos.
        var row = await LockRowAsync(
            tenantId, new QuotationSettings(settings.MinimumUnits, NoTotals), nameof(SaveAsync), cancellationToken);
        // Only the minimum units: the freight tax rate and the freight charge modes live on the same row
        // but are not part of this document (P2, §4.4), so they stay as they were.
        row.MinimumUnits = settings.MinimumUnits;

        var stored = await dbContext.TenantMinimumTotals
            .Where(total => total.TenantId == tenantId)
            .ToListAsync(cancellationToken);
        foreach (var total in stored)
        {
            if (settings.MinimumTotals.TryGetValue(total.Currency.Trim(), out var amount))
            {
                total.Amount = amount;
            }
            else
            {
                dbContext.TenantMinimumTotals.Remove(total);
            }
        }

        foreach (var (currency, amount) in settings.MinimumTotals)
        {
            if (!stored.Any(total => total.Currency.Trim() == currency))
            {
                dbContext.TenantMinimumTotals.Add(
                    new TenantMinimumTotalRow { TenantId = tenantId, Currency = currency, Amount = amount });
            }
        }
    }

    public async Task<Guid?> GetFreightTaxRateIdAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.TenantQuotationSettings
            .AsNoTracking()
            .Where(settings => settings.TenantId == tenantId)
            .Select(settings => settings.FreightTaxRateId)
            .SingleOrDefaultAsync(cancellationToken);

    // Same lock as SaveAsync: a first save of either document creates the row with the default
    // minimum purchase (P2, units and totals), and the other one finds it.
    public async Task SetFreightTaxRateIdAsync(Guid tenantId, Guid? taxRateId, CancellationToken cancellationToken)
    {
        var row = await LockRowAsync(
            tenantId, QuotationSettings.Default, nameof(SetFreightTaxRateIdAsync), cancellationToken);
        row.FreightTaxRateId = taxRateId;
    }

    // Sin fila, las tres y sin por defecto (spec §4.4 y §4.4.1). Un nombre guardado que el enum ya no conozca no
    // apaga nada ni queda por defecto: el CHECK no lo deja entrar, y si algún día un modo desaparece, ignorarlo es
    // lo que no rompe la lectura.
    public async Task<FreightChargeModeSettings> GetFreightChargeModesAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var row = await dbContext.TenantQuotationSettings
            .AsNoTracking()
            .Where(settings => settings.TenantId == tenantId)
            .Select(settings => new { settings.DisabledFreightChargeModes, settings.DefaultFreightChargeMode })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return FreightChargeModeSettings.Untouched;
        }

        var enabled = Enum.GetValues<FreightChargeMode>()
            .Where(mode => !row.DisabledFreightChargeModes.Contains(mode.ToString(), StringComparer.Ordinal))
            .ToHashSet();
        FreightChargeMode? defaultMode =
            Enum.TryParse<FreightChargeMode>(row.DefaultFreightChargeMode, ignoreCase: false, out var parsed)
            && Enum.IsDefined(parsed)
                ? parsed
                : null;
        return new FreightChargeModeSettings(enabled, defaultMode);
    }

    // Mismo bloqueo que la tasa. Se guardan las apagadas, en el orden del enum para que la columna sea estable, y
    // el por defecto en la misma fila: el CHECK que los cruza se evalúa sobre los dos valores nuevos.
    public async Task SetFreightChargeModesAsync(
        Guid tenantId, FreightChargeModeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var row = await LockRowAsync(
            tenantId, QuotationSettings.Default, nameof(SetFreightChargeModesAsync), cancellationToken);
        row.DisabledFreightChargeModes =
            [.. Enum.GetValues<FreightChargeMode>().Where(mode => !settings.Enabled.Contains(mode)).Select(mode => mode.ToString())];
        row.DefaultFreightChargeMode = settings.Default?.ToString();
    }

    // Sin fila, los del owner (spec 2026-11-10 §6).
    public async Task<OrderSettings> GetOrderSettingsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await dbContext.TenantQuotationSettings
            .AsNoTracking()
            .Where(settings => settings.TenantId == tenantId)
            .Select(settings => new OrderSettings(
                settings.RequirePaymentProofToMarkPaid,
                settings.RequireFullPaymentToInvoice,
                settings.AutoArchiveOrders))
            .SingleOrDefaultAsync(cancellationToken)
        ?? OrderSettings.Default;

    // Mismo bloqueo que la tasa y los modos del envío.
    public async Task SetOrderSettingsAsync(Guid tenantId, OrderSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var row = await LockRowAsync(
            tenantId, QuotationSettings.Default, nameof(SetOrderSettingsAsync), cancellationToken);
        row.RequirePaymentProofToMarkPaid = settings.RequirePaymentProofToMarkPaid;
        row.RequireFullPaymentToInvoice = settings.RequireFullPaymentToInvoice;
        row.AutoArchiveOrders = settings.AutoArchive;
    }

    // The parent row is created if missing (ON CONFLICT waits for, then yields to, a concurrent
    // first save) and locked FOR UPDATE until the caller's transaction ends.
    //
    // Los montos de la semilla entran sólo si esta transacción creó la fila, en la misma transacción: una fila
    // que ya existe nunca los recibe, así que no revive los que el tenant borró.
    private async Task<TenantQuotationSettingsRow> LockRowAsync(
        Guid tenantId, QuotationSettings seedIfMissing, string caller, CancellationToken cancellationToken)
    {
        // Without a transaction the lock would be released as soon as the SELECT ends.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                $"QuotationSettingsStore.{caller} must run inside IQuotationsUnitOfWork.BeginTransactionAsync.");
        }

        var created = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO quotations.tenant_quotation_settings (tenant_id, minimum_units)
            VALUES ({tenantId}, {seedIfMissing.MinimumUnits})
            ON CONFLICT (tenant_id) DO NOTHING
            """,
            cancellationToken) == 1;
        if (created)
        {
            // SQL y no el ChangeTracker: SaveAsync lee los montos de la base justo después.
            foreach (var (currency, amount) in seedIfMissing.MinimumTotals)
            {
                await dbContext.Database.ExecuteSqlAsync(
                    $"""
                    INSERT INTO quotations.tenant_minimum_totals (tenant_id, currency, amount)
                    VALUES ({tenantId}, {currency}, {amount})
                    """,
                    cancellationToken);
            }
        }

        // Not composed (no Single/First on top): EF would wrap FOR UPDATE in a subquery. Every
        // mapped column goes in the SELECT, or EF fails to materialize the row.
        return (await dbContext.TenantQuotationSettings
            .FromSql(
                $"""
                SELECT tenant_id, minimum_units, freight_tax_rate_id, disabled_freight_charge_modes,
                       default_freight_charge_mode, require_payment_proof_to_mark_paid,
                       require_full_payment_to_invoice, auto_archive_orders
                FROM quotations.tenant_quotation_settings
                WHERE tenant_id = {tenantId}
                FOR UPDATE
                """)
            .ToListAsync(cancellationToken))
            .Single();
    }
}
