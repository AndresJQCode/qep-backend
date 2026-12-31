using System.Globalization;
using BuildingBlocks.Application;
using BuildingBlocks.Domain.Pricing;
using Modules.Pos.Domain;
using Modules.Pos.Domain.Restaurant;
using Modules.Tenancy.Application;
using Modules.Tenancy.Domain;

namespace Modules.Pos.Application;

/// <summary>Lo que un cobro sabe antes de abrir la transacción.</summary>
/// <param name="Fingerprint">Reconoce el reintento del mismo cuerpo; el mostrador y el cobro de mesa tienen huellas separadas.</param>
public sealed record PosSaleCheckoutRequest(
    Guid TenantId,
    PosSaleId SaleId,
    Guid CashSessionId,
    MemberId Cashier,
    string Fingerprint,
    IReadOnlyList<PosPaymentRequest> Payments,
    Guid? CustomerId);

/// <summary>Lo que cambia entre los dos cobros.</summary>
public sealed record PosSaleDraft(IReadOnlyList<PosSaleLineInput> Lines, PriceRounding Rounding)
{
    public decimal TipAmount { get; init; }

    public TableCheckId? TableCheckId { get; init; }

    /// <summary>
    /// La venta cierra una cuenta que ya tiene pagos y en la que lo que falta vale 0 (spec 913): su total 0 no es un descuento y no
    /// pide <c>pos.sale.discount</c>, o la mesa quedaría sin cómo cobrarse ni liberarse.
    /// </summary>
    public bool SettlesPaidCheck { get; init; }

    /// <summary>Antes de guardar, en la misma transacción que la venta.</summary>
    public Action<PosSale, DateTimeOffset>? OnRegistered { get; init; }

    /// <summary>Después del commit y antes de armar la respuesta.</summary>
    public Func<Task>? OnCommitted { get; init; }
}

/// <summary>
/// El camino común de una venta, del mostrador y del cobro de una mesa (spec 911): transacción, candado del id, repetición, caja,
/// líneas, cliente, venta, número, caja, evento, auditoría y commit, y la relectura si choca al guardar.
/// </summary>
public sealed class PosSaleCheckout(
    ICashSessionRepository sessions,
    IPosSaleRepository sales,
    IPosSaleNumberGenerator numbers,
    IPosUnitOfWork unitOfWork,
    IPosSaleIdLock saleIdLock,
    IPosAuditPublisher auditPublisher,
    IPosSaleEventPublisher saleEvents,
    IPosCashierLookup cashiers,
    IPosCustomerLookup customers,
    ITenantDirectory tenantDirectory,
    IExecutionContext executionContext,
    IClock clock,
    ITenantClock tenantClock)
{
    /// <param name="prepare">
    /// Corre con la caja ya validada y dentro de la transacción: devuelve las líneas, la regla de redondeo y lo propio del cobro.
    /// Lo que lanza revierte todo sin haber escrito nada.
    /// </param>
    public async Task<PosSaleCreation> RunAsync(
        PosSaleCheckoutRequest request,
        Func<CashSession, CancellationToken, Task<PosSaleDraft>> prepare,
        CancellationToken cancellationToken)
    {
        var tenantId = request.TenantId;
        var saleId = request.SaleId;
        var cashier = request.Cashier;
        PosSale sale;
        PosSaleDraft draft;

        // La transacción y el candado van antes de todo lo demás: dos requests con el mismo id se
        // serializan, y un reintento que llega con el primer envío en vuelo espera su commit o su
        // rollback antes de buscar (spec, decisión 55). Lo que lanzan los pasos 3 a 6 revierte la
        // transacción al salir, sin haber escrito nada.
        try
        {
            await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
            await saleIdLock.AcquireAsync(tenantId, saleId, cancellationToken);

            // 2. Repetición: antes de mirar la caja, para que reintentar sea idempotente aunque la
            // caja ya no esté abierta.
            if (await FindReplayAsync(request, cancellationToken) is { } replay)
            {
                return new PosSaleCreation(await RespondAsync(replay, cancellationToken), Created: false);
            }

            // 3. Caja.
            var session = await sessions.FindOpenByCashierAsync(tenantId, cashier, cancellationToken)
                ?? throw new PosDomainException("pos.session.not_open", "The cashier has no open cash session.");
            if (session.Id.Value != request.CashSessionId)
            {
                throw new PosDomainException(
                    "pos.sale.session_mismatch", "The cash session sent is not the cashier's open one.");
            }

            // 4 y 5. Las líneas y lo que cada cobro valida de ellas.
            draft = await prepare(session, cancellationToken);
            var canDiscount = executionContext.HasPermission(PosPermissions.SaleDiscount);

            // 5b. Cliente identificado (spec 2026-10-14): el permiso va antes de leer nada, y los tres
            // 422 son definitivos, así que ninguno gasta número.
            var customer = await ResolveCustomerAsync(tenantId, request.CustomerId, cancellationToken);

            // 6. Venta (valida líneas y pagos). Un total en cero sin descuento sólo sale de
            // productos con precio 0, y regalar también es un descuento.
            var now = clock.UtcNow;
            sale = PosSale.Create(
                saleId, request.Fingerprint, session, draft.Lines, request.Payments.Select(ToInput).ToArray(), now, customer,
                draft.Rounding, draft.TipAmount, draft.TableCheckId);
            if (sale.Total == 0 && !canDiscount && !draft.SettlesPaidCheck)
            {
                throw DiscountNotAllowed();
            }

            // 7. Número adentro de la misma transacción y después de todas las validaciones: un
            // 422 o un 412 no gastan número.
            sale.AssignNumber(await numbers.NextAsync(tenantId, cancellationToken));
            sales.Add(sale);
            session.RegisterSale(sale, now);
            saleEvents.PublishCreated(sale, now);
            auditPublisher.Publish(
                tenantId, executionContext.SubjectId, "pos.sale.created", "pos_sale",
                sale.Id.ToString(), "success", AuditFields(sale), now);
            draft.OnRegistered?.Invoke(sale, now);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        // 8. Choque al guardar: un duplicado en paralelo choca casi siempre en la Version de la caja
        // (412) y a veces en PK_sales. Los dos se tratan igual: limpiar, releer una vez.
        catch (Exception exception) when (exception is RequestConcurrencyException
            || exception is PosDomainException { Code: "pos.sale.id_taken" })
        {
            await unitOfWork.ResetAsync(cancellationToken);
            if (await FindReplayAsync(request, cancellationToken) is { } winner)
            {
                return new PosSaleCreation(await RespondAsync(winner, cancellationToken), Created: false);
            }

            if (exception is PosDomainException)
            {
                // La PK es de una venta de otro tenant: terminal, el cliente genera otro id.
                throw new PosDomainException("pos.sale.id_conflict", "The sale id is already in use.");
            }

            throw;
        }

        if (draft.OnCommitted is { } committed)
        {
            await committed();
        }

        return new PosSaleCreation(await RespondAsync(sale, cancellationToken), Created: true);
    }

    public static RequestForbiddenException DiscountNotAllowed() =>
        new("pos.sale.discount_not_allowed", "Discounts and zero-total sales need the pos.sale.discount permission.");

    private async Task<PosSale?> FindReplayAsync(PosSaleCheckoutRequest request, CancellationToken cancellationToken)
    {
        var existing = await sales.FindAsync(request.TenantId, request.SaleId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        // Otro cajero u otro carrito con el mismo id: la venta vieja nunca se presenta como la nueva.
        return existing.CashierId == request.Cashier
            && string.Equals(existing.RequestFingerprint, request.Fingerprint, StringComparison.Ordinal)
                ? existing
                : throw new PosDomainException("pos.sale.id_conflict", "The sale id belongs to another sale.");
    }

    private async Task<PosSaleCustomer?> ResolveCustomerAsync(
        Guid tenantId, Guid? customerId, CancellationToken cancellationToken)
    {
        if (customerId is not { } id)
        {
            return null;
        }

        if (!executionContext.HasPermission(PosPermissions.SaleCustomer))
        {
            throw new RequestForbiddenException(
                "pos.sale.customer_not_allowed", "Selling to an identified customer needs the pos.sale.customer permission.");
        }

        var found = await customers.FindAsync(tenantId, id, cancellationToken)
            ?? throw new PosDomainException("pos.sale.customer_not_found", "The customer was not found.");
        if (!found.IsActive)
        {
            throw new PosDomainException("pos.sale.customer_inactive", "The customer is inactive.");
        }

        // Spec 2026-11-09: sin documento sólo se vende si el tenant no lo exige al facturar. La política
        // se lee sólo cuando falta el documento, y un tenant sin fila rige por el default (todo exigido).
        if (found.IdentificationType is null || found.IdentificationNumber is null)
        {
            var regional = await tenantDirectory.GetRegionalSettingsAsync(new TenantId(tenantId), cancellationToken);
            var policy = regional?.EffectiveCustomerFieldPolicy ?? CustomerFieldPolicy.Default;
            if (policy.Document.OnBilling)
            {
                throw new PosDomainException(
                    "pos.sale.customer_identification_missing", "The customer has no identification document.");
            }
        }

        return new PosSaleCustomer(found.Id, found.Name, found.IdentificationType, found.IdentificationNumber);
    }

    private Task<PosSaleResponse> RespondAsync(PosSale sale, CancellationToken cancellationToken) =>
        PosSaleResponses.BuildAsync(sale, sessions, cashiers, tenantClock, cancellationToken);

    private static PosPaymentInput ToInput(PosPaymentRequest payment) =>
        new(Enum.Parse<PosPaymentMethod>(payment.Method), payment.Amount, payment.Tendered, payment.Reference);

    // changedFields es el único campo libre del contrato de auditoría (spec, «Descuentos en la
    // auditoría»): discount:{position}:{productCode}:{discountPercentage} y total:0.
    private static string[] AuditFields(PosSale sale)
    {
        var fields = sale.Lines
            .Where(line => line.DiscountPercentage > 0)
            .Select(line => string.Create(
                CultureInfo.InvariantCulture,
                $"discount:{line.Position}:{line.ProductCode}:{line.DiscountPercentage:0.##}"))
            .ToList();
        if (sale.Total == 0)
        {
            fields.Add("total:0");
        }

        return [.. fields];
    }
}
