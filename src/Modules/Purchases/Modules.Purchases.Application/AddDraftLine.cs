using BuildingBlocks.Application;
using FluentValidation;
using FluentValidation.Results;
using Modules.Purchases.Domain;
using Modules.Tenancy.Application;

namespace Modules.Purchases.Application;

/// <summary>El cuerpo de <c>POST /purchases/orders/draft-lines</c>; <c>VariantId</c> es la variante <b>propia</b>.</summary>
public sealed record AddDraftLineRequest(Guid SupplierId, Guid VariantId, decimal Quantity);

/// <summary>
/// La orden a la que quedó el producto. <c>Created</c> dice si esa orden nació en esta llamada o ya existía.
/// </summary>
/// <remarks>BFF: la pantalla de comparar dice «agregado a OC-0007» o «creada OC-0007» sin pedir la orden, y por eso viaja el
/// <c>Number</c> además del <c>OrderId</c>. Responde 200 siempre, también cuando crea la orden: se agrega una línea, no siempre se crea
/// un recurso. No lleva <c>If-Match</c> ni versión: quien llama no ha visto ese borrador, así que no hay versión que mandar.</remarks>
public sealed record DraftLineDto(Guid OrderId, string Number, bool Created);

public sealed record AddDraftLineCommand(Guid TenantId, Guid SupplierId, Guid VariantId, decimal Quantity) : ICommand<DraftLineDto>;

/// <summary>
/// La forma del cuerpo: ids que existan y una cantidad positiva que quepa en <c>numeric(10,2)</c> (un valor que no cabe es un 500 de
/// Postgres, 22003). El dominio ya valida, pero el validador es el que da el campo en el mapa <c>errors</c>.
/// </summary>
public sealed class AddDraftLineValidator : AbstractValidator<AddDraftLineCommand>
{
    public AddDraftLineValidator()
    {
        RuleFor(command => command.SupplierId).NotEqual(Guid.Empty);
        RuleFor(command => command.VariantId).NotEqual(Guid.Empty);
        RuleFor(command => command.Quantity)
            .GreaterThan(0m)
            .PrecisionScale(PurchaseOrderWriteRules.QuantityPrecision, PurchaseOrderWriteRules.Scale, ignoreTrailingZeros: true);
    }
}

/// <summary>
/// Lleva un producto propio al borrador de un proveedor (tarjeta 617, CA-3 a CA-6): usa el borrador <b>más reciente que creó quien llama</b>
/// para ese proveedor (nunca el de otra persona) o crea uno, y suma la cantidad si el producto ya está. La línea sale del mismo
/// <see cref="PurchaseOrderLineBuilder"/> del alta: con un mayorista, su variante y su lista; con un externo, el costo y la moneda del
/// vínculo. El vínculo lo elige <see cref="SupplierOffersReader"/>, el mismo que la pantalla de comparar mostró.
/// <para>Las guardas, en el orden del contrato y todas <b>antes de abrir la transacción</b> (un rechazo no gasta un número): 403, 422 de
/// forma, 403 sin membresía, 404 proveedor, 422 inactivo, 422 variante propia, 404 vínculo, 422 costo y las del catálogo del mayorista.
/// Dentro de la transacción: el borrador (candado de la persona y fila <c>FOR UPDATE</c>), 422 si la suma no cabe o si el borrador está
/// lleno. <b>Nunca responde 412:</b> la fila bloqueada hace que quien edita el mismo borrador sea quien reciba el 412.</para>
/// <para>No usa <c>Replace</c>: el resto del borrador conserva sus ids, sus costos, sus notas, su envío y sus retenciones. Y sumar
/// cantidad no vuelve a preciar (D-8): la línea conserva su costo, que puede haberlo escrito una persona.</para>
/// </summary>
public sealed class AddDraftLineHandler(
    IExecutionContext executionContext,
    IMembershipDirectory membershipDirectory,
    IClock clock,
    IPurchasesSupplierLookup suppliers,
    IPurchasesCatalogLookup catalog,
    SupplierOffersReader offers,
    PurchaseOrderLineBuilder lineBuilder,
    PurchaseOrderCreator creator,
    IPurchaseOrderRepository orders,
    IPurchasesUnitOfWork unitOfWork,
    IPurchasesAuditPublisher auditPublisher,
    IValidator<AddDraftLineCommand> validator)
    : ICommandHandler<AddDraftLineCommand, DraftLineDto>
{
    internal static readonly string[] WrittenFields = ["lines"];

    // numeric(10,2): 8 enteros y 2 decimales. Lo mismo que PurchaseOrderWriteRules exige a cada cantidad, pero de la suma.
    private const decimal QuantityLimit = 100_000_000m;

    public async Task<DraftLineDto> HandleAsync(AddDraftLineCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        PurchasesAuthorization.EnsureAuthorized(executionContext, command.TenantId, PurchasesPermissions.OrderManage);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var memberId = await PurchasesAuthorization.ResolveMemberAsync(
            executionContext, membershipDirectory, command.TenantId, cancellationToken);

        var supplier = await suppliers.FindAsync(command.TenantId, command.SupplierId, cancellationToken)
            ?? throw PurchasesConflicts.SupplierNotFound(command.SupplierId);
        if (!supplier.IsActive)
        {
            throw PurchaseOrderLineBuilder.SupplierInactive();
        }

        var variants = await catalog.FindVariantsAsync(command.TenantId, [command.VariantId], cancellationToken);
        if (!variants.ContainsKey(command.VariantId))
        {
            throw new PurchasesDomainException(
                PurchasesErrorCodes.LineNotInCatalog, $"Variant '{command.VariantId}' is not in the catalog.");
        }

        var offer = await offers.FindAsync(command.TenantId, supplier, command.VariantId, cancellationToken)
            ?? throw PurchasesConflicts.SupplierProductNotFound(command.SupplierId, command.VariantId);

        var build = await lineBuilder.BuildAsync(command.TenantId, ToWriteCommand(command, supplier, offer), cancellationToken);
        var line = build.Lines[0];

        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        var now = clock.UtcNow;
        var draft = await orders.FindLatestDraftForUpdateAsync(
            command.TenantId, memberId, command.SupplierId, build.SupplierTenantId, build.Currency, cancellationToken);

        PurchaseOrder order;
        if (draft is null)
        {
            order = await creator.CreateAsync(
                command.TenantId, command.SupplierId, notes: null, build, memberId, now, charges: null, cancellationToken);
        }
        else
        {
            EnsureFits(draft, line);
            draft.AddOrIncreaseLine(line, now, build.ShowPrices);
            auditPublisher.Publish(
                command.TenantId,
                executionContext.SubjectId,
                PurchasesAuditActions.Updated,
                PurchasesAuditActions.Resources.PurchaseOrder,
                draft.Id.ToString(),
                "success",
                WrittenFields,
                now);
            order = draft;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new DraftLineDto(order.Id.Value, order.Number, Created: draft is null);
    }

    // Con un mayorista vinculado la línea se pide por la variante del mayorista que dice el vínculo y el costo sale de su lista; con
    // uno externo, por la variante propia con el costo y la moneda guardados (una línea externa exige costo). Un vínculo externo de un
    // proveedor que hoy es mayorista no tiene variante suya: se pide con la propia y el catálogo del mayorista responde 403 o 422
    // (D-10), que es la respuesta que el contrato nombra, sin atraparla.
    private static CreatePurchaseOrderCommand ToWriteCommand(
        AddDraftLineCommand command, PurchasesSupplierRef supplier, SupplierOffer offer)
    {
        if (supplier.LinkedTenantId is not null)
        {
            return new CreatePurchaseOrderCommand(
                command.TenantId,
                command.SupplierId,
                string.Empty,
                null,
                [new PurchaseOrderLineInput(offer.Link.SupplierVariantId ?? command.VariantId, command.Quantity, null)]);
        }

        if (offer.UnitCost is not { } unitCost || offer.Currency is not { } currency)
        {
            throw new ValidationException(
                [new ValidationFailure(nameof(AddDraftLineCommand.VariantId), "The supplier has no stored cost for this product.")]);
        }

        return new CreatePurchaseOrderCommand(
            command.TenantId,
            command.SupplierId,
            currency,
            null,
            [new PurchaseOrderLineInput(command.VariantId, command.Quantity, unitCost)]);
    }

    // Dentro de la transacción y con el borrador bloqueado: ahí se sabe qué línea hay y cuántas. Lo que lanza acá deshace la
    // transacción al liberarla.
    private static void EnsureFits(PurchaseOrder draft, PurchaseOrderLineDraft line)
    {
        if (draft.LineOf(line) is { } existing)
        {
            if ((existing.Quantity ?? 0m) + line.Quantity >= QuantityLimit)
            {
                throw new ValidationException(
                    [new ValidationFailure(nameof(AddDraftLineCommand.Quantity), "The quantity added to the existing line does not fit.")]);
            }

            return;
        }

        if (draft.Lines.Count >= PurchaseOrder.MaxLines)
        {
            throw new ValidationException(
                [new ValidationFailure(
                    nameof(AddDraftLineCommand.VariantId),
                    $"The draft already has {PurchaseOrder.MaxLines} lines.")]);
        }
    }
}
