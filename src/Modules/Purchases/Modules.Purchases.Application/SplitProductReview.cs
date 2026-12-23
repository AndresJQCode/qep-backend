using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

public sealed record SplitProductReviewCommand(Guid TenantId, Guid VariantId, IReadOnlyList<ProductReviewMove>? Moves) : ICommand<bool>
{
    /// <summary>
    /// El tope de <c>moves</c> (tarjeta 686). Un movimiento es un origen (proveedor y producto suyo) de un solo producto propio: 200 queda
    /// muy por encima de un caso real. Es propio: el tope de líneas de una orden (<c>PurchaseOrder.MaxLines</c>) puede cambiar por separado.
    /// </summary>
    public const int MaxMoves = 200;

    public static SplitProductReviewCommand From(Guid tenantId, Guid variantId, SplitProductReviewRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return new(tenantId, variantId, request.Moves);
    }
}

/// <summary>
/// La forma del cuerpo de <c>split</c> (tarjeta 619). El nombre y el código son texto libre: aunque el dominio los valide, el validador
/// da el campo del 422 <c>validation.failed</c>, con el índice del movimiento (<c>moves[1].newProduct.code</c>):
/// <list type="bullet">
/// <item><c>moves</c>: al menos uno y no más de <see cref="SplitProductReviewCommand.MaxMoves"/> (con más, no se mira ninguna otra regla del
/// cuerpo: no se recorre la lista), ninguno nulo (<c>moves[i]</c>) y ningún origen repetido (el segundo, <c>moves[i]</c>).</item>
/// <item><c>moves[i].supplierId</c> y <c>moves[i].supplierVariantId</c>: no vacíos.</item>
/// <item>El destino: <see cref="SupplierProductTargetRules"/>, las mismas reglas del vínculo de un producto del proveedor (uno solo de
/// <c>variantId</c> o <c>newProduct</c>, con los topes de nombre y código).</item>
/// <item><c>moves[i].variantId</c>: distinta de la variante de la ruta: lo que se queda con el producto revisado no va en <c>moves</c>.</item>
/// </list>
/// </summary>
public sealed class SplitProductReviewValidator : AbstractValidator<SplitProductReviewCommand>
{
    public SplitProductReviewValidator()
    {
        RuleFor(command => command.Moves)
            .Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(moves => moves!.Count <= SplitProductReviewCommand.MaxMoves)
            .WithMessage($"A split cannot have more than {SplitProductReviewCommand.MaxMoves} moves.");

        // Pasado el tope, ninguna otra regla recorre la lista: `Cascade(Stop)` sólo detiene las de su propia regla, y lo que detiene a
        // las demás es este `When`.
        When(
            command => command.Moves is not { Count: > SplitProductReviewCommand.MaxMoves },
            () =>
            {
                RuleForEach(command => command.Moves).NotNull();
                RuleFor(command => command.Moves).Custom(ValidateSourcesAreNotRepeated);
                // El proveedor se arma por petición, con la variante de la ruta. Lo recorre sin instancia la guarda de claves de
                // arquitectura (ValidationErrorKeyTests), que pide el validador hijo con el padre nulo: de ahí el `?.`.
                RuleForEach(command => command.Moves).SetValidator(command => new ProductReviewMoveValidator(command?.VariantId ?? Guid.Empty));
            });
    }

    // Una sola pasada. El segundo movimiento del mismo origen es el que falla (en `Moves[i]`): el primero queda como la decisión.
    // Una lista nula y un movimiento nulo se saltan: los marcan sus propias reglas.
    private static void ValidateSourcesAreNotRepeated(IReadOnlyList<ProductReviewMove>? moves, ValidationContext<SplitProductReviewCommand> context)
    {
        if (moves is null)
        {
            return;
        }

        var seen = new HashSet<(Guid SupplierId, Guid SupplierVariantId)>();
        for (var index = 0; index < moves.Count; index++)
        {
            if (moves[index] is { } move && !seen.Add((move.SupplierId, move.SupplierVariantId)))
            {
                context.AddFailure(new ValidationFailure($"Moves[{index}]", "The same source cannot be moved twice."));
            }
        }
    }
}

/// <summary>Un movimiento de <c>split</c>: el origen, y el destino con las reglas compartidas del vínculo.</summary>
internal sealed class ProductReviewMoveValidator : AbstractValidator<ProductReviewMove>
{
    public ProductReviewMoveValidator(Guid reviewedVariantId)
    {
        RuleFor(move => move.SupplierId).NotEmpty();
        RuleFor(move => move.SupplierVariantId).NotEmpty();
        SupplierProductTargetRules.AddTo(this);
        RuleFor(move => move.VariantId)
            .NotEqual(reviewedVariantId)
            .When(move => move.VariantId is not null)
            .WithMessage("The product that stays is not moved: leave that source out of moves.");
    }
}

/// <summary>
/// «Son distintos» (tarjeta 619, CA-3 a CA-5): cada origen nombrado en <c>moves</c> se vincula con su producto, existente o nuevo (que
/// se crea en el mismo guardado), y los demás se quedan con el producto revisado. Lo resuelve <see cref="ProductReviewResolver"/>: todo o
/// nada, y corrige las líneas de las órdenes confirmadas cuya recepción no ha empezado sin mover stock. Orden de las guardas: 403
/// (<c>purchases.order.manage</c> en el tenant activo, nunca 404), 422 de la forma del cuerpo, 404 <c>catalog.product.not_found</c>, 409
/// <c>purchases.product_review.resolved</c> (sin revisión pendiente, o un origen que ya no lo está), 422 en <c>moves[i].variantId</c> si
/// la variante elegida no es del tenant y 409 <c>catalog.product.code_taken</c> en <c>moves[i].newProduct.code</c>. Va sin
/// <c>If-Match</c>: el 409 cumple ese papel.
/// </summary>
public sealed class SplitProductReviewHandler(
    IExecutionContext executionContext,
    IValidator<SplitProductReviewCommand> validator,
    ProductReviewResolver resolver)
    : ICommandHandler<SplitProductReviewCommand, bool>
{
    public async Task<bool> HandleAsync(SplitProductReviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);

        await resolver.ResolveAsync(command.TenantId, command.VariantId, [.. command.Moves!], cancellationToken);
        return true;
    }
}
