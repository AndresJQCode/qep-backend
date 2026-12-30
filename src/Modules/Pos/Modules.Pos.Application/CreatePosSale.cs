using BuildingBlocks.Application;
using FluentValidation;
using Modules.Pos.Domain;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application;

/// <param name="Id">Lo genera el cliente al abrir el cobro: es la clave de idempotencia.</param>
/// <param name="CustomerId">Cliente identificado de la venta; opcional y al final para que lo construido sin él compile igual.</param>
public sealed record CreatePosSaleCommand(
    Guid TenantId,
    Guid Id,
    Guid CashSessionId,
    IReadOnlyList<PosSaleLineRequest> Lines,
    IReadOnlyList<PosPaymentRequest> Payments,
    Guid? CustomerId = null) : ICommand<PosSaleCreation>;

/// <param name="Created">false en una repetición reconocida: el endpoint responde 200 en vez de 201.</param>
public sealed record PosSaleCreation(PosSaleResponse Sale, bool Created);

public sealed class CreatePosSaleValidator : AbstractValidator<CreatePosSaleCommand>
{
    public CreatePosSaleValidator()
    {
        RuleFor(command => command.Id).NotEmpty();
        RuleFor(command => command.CashSessionId).NotEmpty();
        RuleFor(command => command.Lines).NotEmpty()
            .Must(lines => lines is null || lines.Count <= PosLimits.MaxLines).WithMessage("A sale cannot have more than 200 lines.");
        RuleForEach(command => command.Lines).NotNull().ChildRules(line =>
        {
            line.RuleFor(value => value.VariantId).NotEmpty();
            line.RuleFor(value => value.Quantity)
                .GreaterThan(0m).LessThanOrEqualTo(PosLimits.MaxQuantity)
                .Must(PosLimits.HasValidScale).WithMessage("The quantity accepts at most 2 decimals.");
            line.RuleFor(value => value.DiscountPercentage)
                .InclusiveBetween(0m, 100m)
                .Must(PosLimits.HasValidScale).WithMessage("The discount accepts at most 2 decimals.");
            line.RuleFor(value => value.ExpectedUnitPrice)
                .GreaterThanOrEqualTo(0m)
                .Must(PosLimits.HasValidScale).WithMessage("The price accepts at most 2 decimals.");
            line.RuleFor(value => value.ExpectedTaxPercentage).InclusiveBetween(0, 100);
        });
        // Un Guid.Empty es validation.failed (paso 1), nunca un código pos.*: el frontend toma esos como definitivos.
        RuleFor(command => command.CustomerId).NotEqual(Guid.Empty).When(command => command.CustomerId is not null);
        RuleFor(command => command.Payments).WithinPaymentLimit();
        RuleForEach(command => command.Payments).NotNull().ChildRules(PosPaymentRules.Add);
    }
}

public sealed class CreatePosSaleHandler(
    PosSaleCheckout checkout,
    IPosProductLookup products,
    IPosVariantCostLookup costs,
    IMembershipDirectory membershipDirectory,
    ITenantPriceRounding priceRounding,
    IExecutionContext executionContext,
    IValidator<CreatePosSaleCommand> validator)
    : ICommandHandler<CreatePosSaleCommand, PosSaleCreation>
{
    public async Task<PosSaleCreation> HandleAsync(CreatePosSaleCommand command, CancellationToken cancellationToken)
    {
        // 1. Lo que se responde aquí (authorization.denied, validation.failed) sale antes de buscar
        // la repetición: el cliente no lo toma como definitivo al reintentar un cobro incierto.
        // Ningún 422 con código pos.* puede salir antes del paso 2, porque el frontend sí trata esos
        // como definitivos: el id vacío lo para el validador (validation.failed) antes de que
        // new PosSaleId lance pos.sale.id_required, y la huella no lanza. Por lo mismo, los cuatro
        // códigos del cliente (403 y tres 422, paso 5b) salen después de la repetición: un cliente
        // desactivado entre el primer envío y el reintento no puede volver definitivo un cobro hecho.
        PosAuthorization.EnsureAuthorized(executionContext, command.TenantId, PosPermissions.SaleCreate);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var cashier = await PosCashierResolver.ResolveAsync(membershipDirectory, executionContext, command.TenantId, cancellationToken);
        var request = new PosSaleCheckoutRequest(
            command.TenantId, new PosSaleId(command.Id), command.CashSessionId, cashier, PosSaleFingerprint.Compute(command),
            command.Payments, command.CustomerId);

        return await checkout.RunAsync(request, (session, token) => PrepareAsync(command, session, token), cancellationToken);
    }

    private async Task<PosSaleDraft> PrepareAsync(
        CreatePosSaleCommand command, CashSession session, CancellationToken cancellationToken)
    {
        // 4. Variantes: el precio y la tasa que se cobran son siempre los del catálogo.
        var lines = await ResolveLinesAsync(command, session, cancellationToken);

        // 5. Descuento.
        if (!executionContext.HasPermission(PosPermissions.SaleDiscount)
            && command.Lines.Any(line => line.DiscountPercentage > 0))
        {
            throw PosSaleCheckout.DiscountNotAllowed();
        }

        // La regla se lee al cobrar y la venta la guarda; el chequeo price_changed del paso 4 no la mira
        // (spec 2026-10-27 D8): si cambió desde la vista previa, el desajuste sale como pago insuficiente.
        var rounding = await priceRounding.GetAsync(command.TenantId, session.Currency, cancellationToken);
        return new PosSaleDraft(lines, rounding);
    }

    private async Task<PosSaleLineInput[]> ResolveLinesAsync(
        CreatePosSaleCommand command, CashSession session, CancellationToken cancellationToken)
    {
        // Por variante (spec 2026-10-20 §4): dos tallas del mismo producto son dos líneas, cada una
        // con su precio y su foto. Los códigos pos.sale.product_* se conservan: son contrato con el
        // frontend.
        var variantIds = command.Lines.Select(line => line.VariantId).Distinct().ToArray();
        var found = await products.FindManyAsync(command.TenantId, variantIds, cancellationToken);
        // El costo de la lista de la caja, igual que el precio (spec 2026-11-10 §4.2): se congela en la línea.
        var unitCosts = await costs.FindAsync(command.TenantId, session.Currency, variantIds, cancellationToken);

        return command.Lines.Select(line =>
        {
            if (!found.TryGetValue(line.VariantId, out var product))
            {
                throw new PosDomainException("pos.sale.product_not_found", $"Variant '{line.VariantId}' was not found.");
            }

            if (!product.IsActive)
            {
                throw new PosDomainException("pos.sale.product_inactive", $"Product '{product.Code}' is inactive.");
            }

            // La lista de la caja, nunca la otra (PosProductMapping.PriceIn).
            if (product.PriceIn(session.Currency) is not { } price)
            {
                throw new PosDomainException(
                    "pos.sale.product_price_unavailable", $"Product '{product.Code}' has no {session.Currency} price.");
            }

            // Basta con que cambie uno: un cambio sólo de tasa no mueve el total (IVA incluido) pero
            // sí el desglose del ticket. La tasa es la efectiva de la caja (spec 2026-11-17 R4): en una
            // caja sin IVA, quien mande la del producto vio otra vista previa.
            var taxPercentage = session.EffectiveTaxPercentage(product.TaxPercentage);
            if (price != line.ExpectedUnitPrice || taxPercentage != line.ExpectedTaxPercentage)
            {
                throw new PosDomainException(
                    "pos.sale.price_changed", $"The price or tax rate of '{product.Code}' changed.");
            }

            // Sin costo en esta moneda queda null: el catálogo exige > 0, así que un cero no existe.
            decimal? unitCost = unitCosts.TryGetValue(line.VariantId, out var cost) ? cost : null;
            return new PosSaleLineInput(
                product.VariantId, product.ProductId, product.Code, product.Name, line.Quantity, price,
                line.DiscountPercentage, taxPercentage, unitCost);
        }).ToArray();
    }
}
