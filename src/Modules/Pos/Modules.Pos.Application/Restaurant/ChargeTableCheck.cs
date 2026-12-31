using System.Globalization;
using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.Application.Restaurant;

/// <summary>Un plato de la cuenta y la cantidad que se cobra de él (spec 913); <c>ItemId</c> es el <c>id</c> que trae la cuenta.</summary>
public sealed record ChargeItemRequest(Guid ItemId, decimal Quantity);

/// <param name="Id">El id de la venta, que genera el cliente: es la clave de idempotencia.</param>
/// <param name="ExpectedTotal">El total de la cuenta que vio el cajero, sin propina. Ausente no es 0.</param>
/// <param name="TipAmount">La propina; sin propina se manda 0. Ausente no es 0.</param>
/// <param name="CustomerId">Cliente identificado; opcional, como en la venta de mostrador.</param>
/// <param name="Items">Qué se cobra (spec 913). Ausente es todo lo que falte; vacío no: una pantalla sin nada elegido no puede
/// terminar cobrando la cuenta entera.</param>
public sealed record ChargeTableCheckCommand(
    Guid TenantId,
    Guid CheckId,
    Guid Id,
    Guid CashSessionId,
    decimal? ExpectedTotal,
    decimal? TipAmount,
    IReadOnlyList<PosPaymentRequest> Payments,
    Guid? CustomerId = null,
    IReadOnlyList<ChargeItemRequest>? Items = null) : ICommand<PosSaleCreation>;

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
        RuleFor(command => command.Items)
            .Cascade(CascadeMode.Stop)
            .Must(items => items is null || (items.Count > 0 && items.Count <= PosLimits.MaxLines))
            .WithMessage($"Elige de 1 a {PosLimits.MaxLines} platos.")
            .Must(items => items is null
                || items.Where(item => item is not null).Select(item => item.ItemId).Distinct().Count()
                    == items.Count(item => item is not null))
            .WithMessage("No repitas un plato.");
        RuleForEach(command => command.Items).NotNull().ChildRules(item =>
        {
            item.RuleFor(value => value.ItemId).NotEmpty();
            item.RuleFor(value => value.Quantity)
                .Cascade(CascadeMode.Stop)
                .GreaterThan(0m)
                .LessThanOrEqualTo(PosLimits.MaxQuantity)
                .Must(PosLimits.HasValidScale).WithMessage("La cantidad admite máximo 2 decimales.");
        });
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
        var selection = Select(check, command.Items);
        var charges = check.SelectForCharge(selection, session.Currency, command.ExpectedTotal!.Value);

        var unitCosts = await costs.FindAsync(
            command.TenantId, session.Currency, charges.Select(charge => charge.Item.VariantId).Distinct().ToArray(),
            cancellationToken);
        var lines = charges
            .Select(charge => new PosSaleLineInput(
                charge.Item.VariantId, charge.Item.ProductId, charge.Item.ProductCode, charge.Item.ProductName,
                charge.Quantity, charge.Item.UnitPrice, 0m,
                session.EffectiveTaxPercentage(charge.Item.TaxPercentage),
                unitCosts.TryGetValue(charge.Item.VariantId, out var cost) ? cost : null,
                // Siempre el importe de la cuenta: en una línea entera da lo mismo y en una parte es lo que la hace sumar exacto.
                FixedLineTotal: charge.Amount,
                CheckItemId: charge.Item.Id))
            .ToArray();

        // La regla fija y no la vigente del tenant: el precio ya es el que vio el cliente.
        return new PosSaleDraft(lines, TableCheck.FixedPrices)
        {
            TipAmount = command.TipAmount!.Value,
            TableCheckId = check.Id,
            // Se mira antes de pagar: con algo ya cobrado y nada de valor pendiente, lo que queda es cerrar la cuenta.
            SettlesPaidCheck = check.PaidTotal > 0 && check.RemainingTotal == 0,
            OnRegistered = (sale, now) =>
            {
                var closed = check.Charge(charges, cashier, now);
                List<string> fields =
                    [$"sale:{sale.Id}", string.Create(CultureInfo.InvariantCulture, $"tip:{sale.TipAmount:0.##}")];
                if (!closed)
                {
                    fields.Add(string.Create(CultureInfo.InvariantCulture, $"remaining:{check.RemainingTotal:0.##}"));
                }

                auditPublisher.Publish(
                    command.TenantId, executionContext.SubjectId, "restaurant.check.charged", "table_check",
                    check.Id.Value.ToString(), "success", [.. fields], now);
            },
            // A cocina no: lo pagado ya estaba entregado.
            OnCommitted = () => realtime.FloorChangedAsync(command.TenantId, check.Id.Value),
        };
    }

    // La cuenta cerrada se dice antes que un plato ajeno, y los dos antes que lo que juzga la cuenta.
    private static List<CheckItemSelection>? Select(TableCheck check, IReadOnlyList<ChargeItemRequest>? items)
    {
        if (items is null)
        {
            return null;
        }

        check.EnsureOpen();
        var selection = items.Select(item => new CheckItemSelection(new CheckItemId(item.ItemId), item.Quantity)).ToList();
        if (selection.FirstOrDefault(chosen => !check.HasItem(chosen.ItemId)) is { } unknown)
        {
            throw TableCheckErrors.ItemNotFound(unknown.ItemId.Value);
        }

        return selection;
    }
}
