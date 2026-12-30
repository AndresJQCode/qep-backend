using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.Application.Restaurant;

/// <param name="Id">El id de la venta, que genera el cliente: es la clave de idempotencia.</param>
/// <param name="ExpectedTotal">El total de la cuenta que vio el cajero, sin propina. Ausente no es 0.</param>
/// <param name="TipAmount">La propina; sin propina se manda 0. Ausente no es 0.</param>
/// <param name="CustomerId">Cliente identificado; opcional y al final, como en la venta de mostrador.</param>
public sealed record ChargeTableCheckCommand(
    Guid TenantId,
    Guid CheckId,
    Guid Id,
    Guid CashSessionId,
    decimal? ExpectedTotal,
    decimal? TipAmount,
    IReadOnlyList<PosPaymentRequest> Payments,
    Guid? CustomerId = null) : ICommand<PosSaleCreation>;

public sealed class ChargeTableCheckValidator : AbstractValidator<ChargeTableCheckCommand>
{
    public ChargeTableCheckValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.CashSessionId).NotEmpty();
        // Sólo que vengan: el valor lo juzgan la cuenta (total_changed) y la propina (restaurant.tip.invalid).
        RuleFor(command => command.ExpectedTotal).NotNull();
        RuleFor(command => command.TipAmount).NotNull();
        RuleFor(command => command.CustomerId).NotEqual(Guid.Empty).When(command => command.CustomerId is not null);
        RuleFor(command => command.Payments).WithinPaymentLimit();
        RuleForEach(command => command.Payments).NotNull().ChildRules(PosPaymentRules.Add);
    }
}

/// <summary>
/// Cobra la cuenta de una mesa (spec 911): nace una venta del POS con la propina aparte y la cuenta queda cobrada, en una sola
/// transacción. El camino de la venta es el mismo del mostrador (<see cref="PosSaleCheckout"/>); aquí cambian las líneas, que salen
/// de los platos con su precio ya fijado y no del catálogo.
/// </summary>
public sealed class ChargeTableCheckHandler(
    PosSaleCheckout checkout,
    ITableCheckRepository checks,
    IPosVariantCostLookup costs,
    IPosAuditPublisher auditPublisher,
    IRestaurantRealtime realtime,
    IMembershipDirectory membershipDirectory,
    ITenantModules tenantModules,
    IExecutionContext executionContext,
    IValidator<ChargeTableCheckCommand> validator)
    : ICommandHandler<ChargeTableCheckCommand, PosSaleCreation>
{
    public async Task<PosSaleCreation> HandleAsync(ChargeTableCheckCommand command, CancellationToken cancellationToken)
    {
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, PosPermissions.SaleCreate);
        // pos.sale.create sólo exige la capacidad pos: sin esto se podría cobrar una mesa con el restaurante apagado.
        await TenantModuleGuard.EnsureEnabledAsync(
            tenantModules, command.TenantId, TenantModuleKeys.Restaurant, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var cashier = await PosCashierResolver.ResolveAsync(
            membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var request = new PosSaleCheckoutRequest(
            command.TenantId, new PosSaleId(command.Id), command.CashSessionId, cashier,
            PosSaleFingerprint.ComputeCharge(command), command.Payments, command.CustomerId);

        return await checkout.RunAsync(
            request, (session, token) => PrepareAsync(command, cashier, session, token), cancellationToken);
    }

    private async Task<PosSaleDraft> PrepareAsync(
        ChargeTableCheckCommand command, MemberId cashier, CashSession session, CancellationToken cancellationToken)
    {
        // Con candado: la comanda, la cancelación u otro cobro de esta cuenta esperan, y lo que se lee es lo que se cobra.
        var check = await checks.FindWithRoundsAsync(
                command.TenantId, new TableCheckId(command.CheckId), forUpdate: true, cancellationToken)
            ?? throw TableCheckErrors.NotFound(command.CheckId);
        var charges = check.SelectForCharge(null, session.Currency, command.ExpectedTotal!.Value);

        var unitCosts = await costs.FindAsync(
            command.TenantId, session.Currency, charges.Select(charge => charge.Item.VariantId).Distinct().ToArray(),
            cancellationToken);
        var lines = charges
            .Select(charge => new PosSaleLineInput(
                charge.Item.VariantId, charge.Item.ProductId, charge.Item.ProductCode, charge.Item.ProductName,
                charge.Quantity, charge.Item.UnitPrice, 0m,
                session.EffectiveTaxPercentage(charge.Item.TaxPercentage),
                unitCosts.TryGetValue(charge.Item.VariantId, out var cost) ? cost : null))
            .ToArray();

        // La regla fija y no la vigente del tenant: el precio ya es el que vio el cliente.
        return new PosSaleDraft(lines, TableCheck.FixedPrices)
        {
            TipAmount = command.TipAmount!.Value,
            TableCheckId = check.Id,
            OnRegistered = (sale, now) =>
            {
                check.Charge(charges, cashier, now);
                auditPublisher.Publish(
                    command.TenantId, executionContext.SubjectId, "restaurant.check.charged", "table_check",
                    check.Id.Value.ToString(), "success",
                    [$"sale:{sale.Id}", string.Create(CultureInfo.InvariantCulture, $"tip:{sale.TipAmount:0.##}")], now);
            },
            // A cocina no: no queda nada pendiente.
            OnCommitted = () => realtime.FloorChangedAsync(command.TenantId, check.Id.Value),
        };
    }
}
