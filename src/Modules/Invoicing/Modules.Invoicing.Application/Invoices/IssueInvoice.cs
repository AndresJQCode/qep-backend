using BuildingBlocks.Application;
using BuildingBlocks.Domain;
using FluentValidation;
using Modules.Invoicing.Domain;
using Modules.Tenancy.Application;

namespace Modules.Invoicing.Application;

/// <summary>La forma de pago que quien factura eligió para un comprobante, en la factura de ese tipo (<c>Order</c> por defecto).
/// <paramref name="ProviderPaymentTypeId"/> es el id de la forma de pago en el proveedor de la empresa.</summary>
public sealed record InvoicePaymentInput(string? Kind, Guid ProofId, string? ProviderPaymentTypeId)
{
    public const int ProviderPaymentTypeIdMaxLength = 50;
}

/// <summary>Generar la factura de un pedido (<c>invoicing.invoice.issue</c>). No tiene ruta propia: lo corre el worker de las tandas por cada
/// pedido (<c>IInvoiceBatchItemInvoker</c>). <paramref name="Payments"/> es opcional: sin él se usa la propuesta de la cuenta de
/// cobro.</summary>
public sealed record IssueInvoiceCommand(Guid TenantId, Guid OrderId, IReadOnlyList<InvoicePaymentInput>? Payments)
    : ICommand<IReadOnlyList<InvoiceDto>>;

/// <summary>La forma de cada forma de pago elegida, la misma en la tanda de uno y en el comando que corre el worker: así los dos validan
/// igual y con las mismas claves de error.</summary>
public static class InvoicePaymentInputRules
{
    public static void Configure(InlineValidator<InvoicePaymentInput> payment)
    {
        ArgumentNullException.ThrowIfNull(payment);
        payment.RuleFor(value => value.Kind).Must(InvoiceSupport.IsKind);
        payment.RuleFor(value => value.ProofId).NotEmpty();
        payment.RuleFor(value => value.ProviderPaymentTypeId)
            .NotEmpty().MaximumLength(InvoicePaymentInput.ProviderPaymentTypeIdMaxLength);
    }
}

/// <summary>La forma del cuerpo (422 <c>validation.failed</c> con el campo en camelCase). Un elemento nulo de <c>payments</c> falla en su
/// propio campo.</summary>
public sealed class IssueInvoiceValidator : AbstractValidator<IssueInvoiceCommand>
{
    public IssueInvoiceValidator()
    {
        RuleForEach(command => command.Payments).NotNull().ChildRules(InvoicePaymentInputRules.Configure);
    }
}

/// <summary>
/// Orden: tenant, permiso y módulo (403) → transacción y <c>pg_advisory_xact_lock</c> por pedido → las filas del pedido
/// (<c>ExpireIfStale</c> primero) → según la tabla:
/// <list type="bullet">
/// <item><description><c>Pending</c> → se retoma: se reenvían los <b>mismos bytes</b> con la <b>misma clave</b>, sin rearmar ni validar, por
/// el proveedor de la fila. Si otra emisión la está mandando (el reclamo de <see cref="Invoice.SendLease"/>) no se vuelve a mandar: es lo
/// que hace que dos «Generar factura» a la vez creen una sola.</description></item>
/// <item><description><c>Created</c>, <c>Stamped</c>, <c>StampRejected</c>, <c>Unknown</c> → se devuelve tal cual, sin llamar al proveedor.
/// Una del pedido ya creada se vuelve a marcar en el pedido (idempotente): cubre el corte entre crear la factura y marcarlo.</description></item>
/// <item><description><c>Rejected</c>, <c>Failed</c>, <c>Annulled</c> o ninguna → se arma una fila nueva: pedido, empresa, proveedor y
/// conexión que la empresa tiene <b>ahora</b> (lo único que lee la asignación vigente), el proveedor la prepara (faltantes, 422
/// <c>not_ready</c>, cuadre previo, 422 <c>totals_mismatch</c>, y lo que necesite escribir antes de salir) y se guardan las filas
/// <c>Pending</c> con la petición entera, el proveedor, la conexión y los plazos del proveedor, y commit.</description></item>
/// </list>
/// Después del commit, fuera de la transacción y sin reintentos propios, el envío por borrador (la del pedido primero, la de flete sólo si la
/// del pedido salió) y el resultado se guarda aparte: creada → <c>Created</c>/<c>Stamped</c> y el pedido se marca; error de validación en un
/// primer intento → <c>Rejected</c> y el pedido sigue libre. La excepción es un rechazo por pagos que no suman por una diferencia de
/// redondeo de hasta un peso: el proveedor propone la petición ajustada y se reenvía una vez con otra clave.
/// <para>Ante la duda la factura queda <b>por confirmar</b> (<c>Pending</c> con <c>unanswered_at</c>), con la misma clave, y decide una
/// persona. Pasa con timeout, red, 5xx, 429, una respuesta ilegible, un error de servicio del proveedor (aun en el primer intento), un
/// rechazo de datos en el reenvío de una que ya tuvo un envío sin respuesta, y al reanudar un envío cuyo reclamo venció sin resultado. Si la
/// petición seguro no salió, la factura sigue <c>Pending</c> sin quedar por confirmar. La de flete cuya factura del pedido no existe en el
/// proveedor (ni <c>Created</c>, ni <c>Stamped</c>, ni <c>StampRejected</c>) nunca se marca sin respuesta: sólo sale después de ella, así
/// que su reclamo vencido es de un envío que se cortó antes de llegarle.</para>
/// </summary>
public sealed class IssueInvoiceHandler(
    IExecutionContext executionContext,
    ITenantModules tenantModules,
    InvoicingAccess access,
    IMembershipDirectory memberships,
    IInvoicingOrders orders,
    ICompanyInvoicingProviderRepository assignments,
    IEnumerable<IInvoicingProvider> providers,
    IInvoiceRepository invoices,
    IInvoicingUnitOfWork unitOfWork,
    IInvoicingAuditPublisher auditPublisher,
    IClock clock,
    IValidator<IssueInvoiceCommand> validator,
    InvoicingStoredCodes codes) : ICommandHandler<IssueInvoiceCommand, IReadOnlyList<InvoiceDto>>
{
    public async Task<IReadOnlyList<InvoiceDto>> HandleAsync(IssueInvoiceCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        await InvoiceSupport.AuthorizeAsync(executionContext, tenantModules, access, command.TenantId, cancellationToken);
        await validator.ValidateAndThrowAsync(command, cancellationToken);
        var memberId = await memberships.FindActiveMembershipIdAsync(executionContext.SubjectId, command.TenantId, cancellationToken)
            ?? throw InvoicingAuthorization.Denied();

        var prepared = await PrepareAsync(command, memberId, cancellationToken);
        if (prepared.ToSend.Count > 0)
        {
            await SendAsync(prepared, cancellationToken);
        }

        await EnsureOrderMarkedAsync(prepared, cancellationToken);
        var now = clock.UtcNow;
        var current = InvoiceSupport.Current(prepared.Rows);
        return
        [
            .. current.Select(row => InvoiceDto.From(
                row,
                InvoiceSupport.ProviderRefOf(providers, row.ProviderKey),
                codes,
                now,
                prepared.OrderMarkFailed && row.Kind == InvoiceKind.Order,
                waitsForOrder: InvoiceSupport.IsFreightWaitingForTheOrder(row, current))),
        ];
    }

    private sealed record Prepared(Guid TenantId, Guid OrderId, List<Invoice> Rows, List<Invoice> ToSend)
    {
        /// <summary>El pedido no se pudo marcar aunque la factura exista (anulado o marcado a mano): se avisa en la fila del pedido.</summary>
        public bool OrderMarkFailed { get; set; }
    }

    // El tramo con el candado: decide, arma, deja que el proveedor escriba lo suyo y guarda las filas Pending. Todo o nada hasta el commit.
    private async Task<Prepared> PrepareAsync(IssueInvoiceCommand command, Guid memberId, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        await using var transaction = await unitOfWork.BeginTransactionAsync(cancellationToken);
        await unitOfWork.LockOrderAsync(command.OrderId, cancellationToken);

        var rows = (await invoices.ListByOrderAsync(command.TenantId, command.OrderId, cancellationToken)).ToList();
        var expired = rows.Count(row => row.ExpireIfStale(now));
        var live = rows.Where(row => row.IsLive).ToList();

        Prepared prepared;
        if (live.Count > 0)
        {
            prepared = await ResumeAsync(command, rows, live, now, cancellationToken);
        }
        else
        {
            prepared = await BuildNewAsync(command, memberId, rows, now, cancellationToken);
        }

        if (expired > 0 || prepared.ToSend.Count > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return prepared;
    }

    private async Task<Prepared> ResumeAsync(
        IssueInvoiceCommand command,
        List<Invoice> rows,
        List<Invoice> live,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Sólo las Pending se reenvían, y no las que otra petición ya está mandando. Lo demás se devuelve tal cual.
        var pending = live.Where(row => row.Status == InvoiceStatus.Pending).OrderBy(row => row.Kind).ToList();
        if (pending.Count == 0)
        {
            return new Prepared(command.TenantId, command.OrderId, rows, []);
        }

        // Con el proveedor de la fila ya no registrado, o su conexión inutilizable, es 409 y la fila no cambia: se resuelve antes de
        // reclamar nada.
        foreach (var (providerKey, connectionId) in pending.Select(row => (row.ProviderKey, row.ConnectionId)).Distinct())
        {
            await InvoiceSupport.ProviderOf(providers, providerKey)
                .EnsureConnectionUsableAsync(command.TenantId, connectionId, cancellationToken);
        }

        var toSend = pending.Where(row => !row.IsBeingSent(now)).ToList();
        var orderInvoiced = IsInvoiced(rows);
        foreach (var row in toSend)
        {
            // Un reclamo vencido que sigue puesto, o un motivo de envío sin unanswered_at, es un
            // envío sin respuesta que falta registrar: se anota antes de reclamar de nuevo. Salvo en la de flete mientras la del pedido
            // no exista: sólo sale después de ella, así que su reclamo vencido es de un envío que se cortó antes de llegarle.
            var mayHaveLeft = row.Kind != InvoiceKind.Freight || orderInvoiced;
            if (mayHaveLeft && row.RecoverInterruptedSend(now))
            {
                InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceUnanswered, now);
            }

            row.BeginSend(now);
        }

        return new Prepared(command.TenantId, command.OrderId, rows, toSend);
    }

    private async Task<Prepared> BuildNewAsync(
        IssueInvoiceCommand command,
        Guid memberId,
        List<Invoice> rows,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Con las mismas precondiciones de la marca manual (anulado, ya facturado, sin pagar, datos del cliente): 422 antes de nada más.
        var order = await orders.FindForInvoicingAsync(command.TenantId, command.OrderId, cancellationToken)
            ?? throw new ResourceNotFoundException("order.order.not_found", $"Order '{command.OrderId}' was not found.");
        if (order.CompanyId is not { } companyId)
        {
            throw new InvoicingDomainException(InvoicingErrorCodes.InvoiceNoCompany, "The billing account of the order has no company.");
        }

        // El compartido de la asignación de la empresa se toma antes de leer con qué conexión factura y se sostiene hasta el commit de las
        // filas Pending: una reasignación de esa empresa espera, con el plazo de comando de Npgsql; las demás empresas no.
        await unitOfWork.HoldCompanyAssignmentAsync(command.TenantId, companyId, cancellationToken);

        // La asignación vigente de la empresa se lee sólo aquí, al armar una factura nueva: decide el proveedor y la conexión que la fila
        // guarda para siempre.
        var assignment = await assignments.FindAsync(command.TenantId, companyId, cancellationToken);
        if (assignment is not { ProviderKey: { } providerKey, ConnectionId: { } connectionId })
        {
            throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceNoConnection, "No invoicing connection is configured to invoice with the company of the order.");
        }

        var provider = InvoiceSupport.ProviderOf(providers, providerKey);
        var payments = (command.Payments ?? [])
            .Select(choice => new InvoicePaymentChoice(
                InvoiceSupport.ParseKind(choice.Kind), choice.ProofId, choice.ProviderPaymentTypeId!.Trim()))
            .ToList();

        var preparation = await provider.PrepareAsync(
            new InvoicePreparationRequest(command.TenantId, connectionId, command.OrderId, payments, InvoicePreparationMode.Issue),
            cancellationToken);
        var ready = preparation switch
        {
            InvoicePreparation.Ready built => built,
            InvoicePreparation.NotReady notReady => throw new InvoiceNotReadyException(notReady.Missing),
            InvoicePreparation.TotalsMismatch mismatch => throw new InvoiceTotalsMismatchException(mismatch.QepTotal, mismatch.ComputedTotal),
            InvoicePreparation.Refused { Reason: InvoicePreparationRefusal.CurrencyUnsupported } => throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceCurrencyUnsupported, "Only orders in Colombian pesos can be invoiced."),
            InvoicePreparation.Refused => throw new InvoicingDomainException(
                InvoicingErrorCodes.InvoiceNoConnection, "No invoicing connection is configured to invoice with the company of the order."),
            _ => throw new InvalidOperationException("Unknown preparation."),
        };

        var toSend = new List<Invoice>();
        foreach (var draft in ready.Drafts)
        {
            var row = Invoice.PendingFor(
                Guid.CreateVersion7(),
                command.TenantId,
                provider.Key,
                connectionId,
                command.OrderId,
                draft.Kind,
                draft.Payload,
                ready.OrderVersion,
                memberId,
                now,
                provider.Timings);
            // El reclamo del envío nace con la fila: otro «Generar factura» que espere el candado la ve en camino y no la manda de nuevo.
            row.BeginSend(now);
            invoices.Add(row);
            rows.Add(row);
            toSend.Add(row);
        }

        return new Prepared(command.TenantId, command.OrderId, rows, toSend);
    }

    // El tramo sin candado: el envío y su resultado, fila por fila. Cualquier resultado que no sea «creada» corta: la de flete no sale antes
    // de saber qué pasó con la del pedido.
    private async Task SendAsync(Prepared prepared, CancellationToken cancellationToken)
    {
        var ordered = prepared.ToSend.OrderBy(value => value.Kind).ToList();
        for (var index = 0; index < ordered.Count; index++)
        {
            var row = ordered[index];
            if (cancellationToken.IsCancellationRequested)
            {
                // El llamador se detuvo antes de mandar las que faltan (por ejemplo, entre la del pedido y la de flete): no salen. Se
                // sueltan sus reclamos sin dejarlas por confirmar y se relanza la cancelación.
                var now = clock.UtcNow;
                foreach (var unsent in ordered.Skip(index))
                {
                    unsent.MarkTransient(null, now);
                }

                await unitOfWork.SaveChangesAsync(CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (row.Kind == InvoiceKind.Freight && !IsInvoiced(prepared.Rows))
            {
                // La del pedido no salió (rechazada, sin saber o todavía en camino): la de flete espera. Se suelta su reclamo.
                row.MarkTransient(null, clock.UtcNow);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                continue;
            }

            InvoiceSendResult result;
            try
            {
                result = await CreateAsync(prepared, row, cancellationToken);
            }
            catch (InvoicingConnectionUnavailableException)
            {
                // La conexión dejó de poderse usar entre la comprobación (o la preparación) y el envío, y no salió nada hacia el proveedor.
                // Las filas ya están guardadas con su intento contado: se sueltan los reclamos para no dejar el pedido «en envío» hasta
                // que venzan.
                var now = clock.UtcNow;
                foreach (var unsent in ordered.Skip(index))
                {
                    unsent.MarkTransient(null, now);
                }

                await unitOfWork.SaveChangesAsync(CancellationToken.None);
                throw;
            }

            var proceed = await ApplyAsync(prepared, row, result);
            if (!proceed)
            {
                break;
            }
        }
    }

    // Si el proveedor rechaza los pagos por redondeo y propone la petición ajustada, se guarda antes de salir (si el proceso muere en
    // medio, la reanudación manda esos bytes con esa clave) y sale una sola vez: lo que conteste es el resultado.
    private async Task<InvoiceSendResult> CreateAsync(Prepared prepared, Invoice row, CancellationToken cancellationToken)
    {
        var provider = InvoiceSupport.ProviderOf(providers, row.ProviderKey);
        var result = await PostAsync();
        if (result is not InvoiceSendResult.Rejected { Kind: InvoiceRejection.PaymentsTotal, AdjustedPayload: { } adjusted }
            || row.UnansweredAt is not null)
        {
            return result;
        }

        var now = clock.UtcNow;
        row.ResendAdjusted(adjusted, now);
        foreach (var waiting in prepared.ToSend.Where(value => value != row && value.Status == InvoiceStatus.Pending))
        {
            waiting.RenewClaim(now);
        }

        InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoicePaymentsAdjusted, now);
        // Registra una respuesta ya recibida: no se cancela con el token del llamador.
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        return await PostAsync();

        Task<InvoiceSendResult> PostAsync() => provider.SendAsync(
            new InvoiceSendRequest(row.TenantId, row.ConnectionId, row.RequestJson, row.IdempotencyKey), cancellationToken);
    }

    private static bool IsInvoiced(IEnumerable<Invoice> rows) =>
        rows.Any(row => row is { Kind: InvoiceKind.Order, Status: InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected });

    // Devuelve si se puede seguir con la siguiente factura. El proveedor ya contestó: registrar esa respuesta (la fila, el pedido) no se
    // cancela con el token del llamador. Con la factura creada, un guardado cortado dejaría la fila Pending y alguien tendría que
    // confirmarla a mano.
    private async Task<bool> ApplyAsync(Prepared prepared, Invoice row, InvoiceSendResult result)
    {
        var cancellationToken = CancellationToken.None;
        var now = clock.UtcNow;
        switch (result)
        {
            case InvoiceSendResult.Created created:
                row.MarkCreated(created.ProviderInvoiceId, created.Number, created.Total, created.TaxAuthorityId, now);
                if (row.Kind == InvoiceKind.Order
                    && await orders.GetVersionAsync(prepared.TenantId, prepared.OrderId, cancellationToken) is { } version
                    && version != row.OrderVersion)
                {
                    // El pedido cambió mientras el proveedor creaba la factura: la pantalla lo avisa para que alguien revise.
                    row.MarkOrderChanged();
                }

                InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceCreated, now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                if (row.Kind == InvoiceKind.Order)
                {
                    await TryMarkAsync(prepared, row, cancellationToken);
                }

                return true;

            case InvoiceSendResult.Rejected rejected:
                var serviceOutage = rejected.Kind == InvoiceRejection.ProviderOutage;
                var alreadyUnanswered = row.UnansweredAt is not null;
                var isRejected = row.RecordRejection(
                    InvoiceSupport.RejectionCodeOf(rejected.Kind),
                    rejected.ErrorDetail,
                    rejected.ExpectedPaymentsTotal,
                    serviceOutage,
                    now);
                if (isRejected)
                {
                    InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceRejected, now);
                    if (row.Kind == InvoiceKind.Order)
                    {
                        // La de flete no salió nunca: se descarta, y el pedido queda libre para armarse otra vez.
                        foreach (var sibling in prepared.Rows.Where(value => value is { Kind: InvoiceKind.Freight, Status: InvoiceStatus.Pending }))
                        {
                            sibling.MarkFailed(
                                InvoicingErrorCodes.InvoiceOrderRejected, "The order invoice was rejected, so the freight invoice was not sent.", now);
                        }
                    }
                }
                else
                {
                    // Queda por confirmar. Se audita la primera vez, y cada rechazo de datos retenido por un envío anterior sin respuesta;
                    // otra caída de servicio sobre una que ya lo estaba no agrega nada.
                    if (!alreadyUnanswered || !serviceOutage)
                    {
                        InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceUnanswered, now);
                    }

                    ReleaseWaiting(prepared, row, now);
                }

                await unitOfWork.SaveChangesAsync(cancellationToken);
                return false;

            case InvoiceSendResult.NoAnswer noAnswer:
                // El motivo queda en la fila para que el pedido le diga al tenant qué pasó. En los dos casos sigue Pending, se suelta el
                // reclamo y el reenvío manda lo mismo con la misma clave.
                var errorCode = InvoiceSupport.TransientCodeOf(noAnswer.Reason);
                if (!noAnswer.MayHaveLeft)
                {
                    row.MarkTransient(errorCode, now);
                }
                else if (row.MarkUnanswered(errorCode, null, now))
                {
                    InvoiceSupport.Audit(auditPublisher, executionContext, row, InvoicingAuditActions.InvoiceUnanswered, now);
                }

                ReleaseWaiting(prepared, row, now);
                await unitOfWork.SaveChangesAsync(cancellationToken);
                return false;

            default:
                throw new InvalidOperationException("Unknown invoice result.");
        }
    }

    // La del pedido no salió bien y corta el envío: la de flete de esta petición nunca salió. Suelta su reclamo en el mismo guardado; si
    // lo conservara, el siguiente reenvío la tomaría por un envío cortado y la dejaría por confirmar.
    private static void ReleaseWaiting(Prepared prepared, Invoice sent, DateTimeOffset now)
    {
        if (sent.Kind != InvoiceKind.Order)
        {
            return;
        }

        foreach (var waiting in prepared.ToSend.Where(value => value is { Kind: InvoiceKind.Freight, Status: InvoiceStatus.Pending }))
        {
            waiting.MarkTransient(null, now);
        }
    }

    // Una factura del pedido ya creada y todavía sin marca en el pedido (el proceso murió entre una cosa y la otra): se vuelve a marcar.
    // La marca es idempotente: con la misma marca no hace nada.
    private async Task EnsureOrderMarkedAsync(Prepared prepared, CancellationToken cancellationToken)
    {
        // Si la del pedido salió en esta petición, ApplyAsync ya la marcó.
        if (prepared.ToSend.Any(value => value.Kind == InvoiceKind.Order))
        {
            return;
        }

        var row = prepared.Rows.FirstOrDefault(value => value is
        {
            Kind: InvoiceKind.Order,
            Status: InvoiceStatus.Created or InvoiceStatus.Stamped or InvoiceStatus.StampRejected,
            Number: not null,
        });
        if (row is not null)
        {
            await TryMarkAsync(prepared, row, cancellationToken);
        }
    }

    // La factura ya existe en el proveedor: que el pedido no se pueda marcar (se anuló o alguien lo marcó a mano en medio) no deshace nada ni
    // debe dejar la emisión fallando para siempre. La fila queda Created, el resultado lleva el aviso y la siguiente emisión reintenta sólo
    // la marca.
    private async Task TryMarkAsync(Prepared prepared, Invoice row, CancellationToken cancellationToken)
    {
        try
        {
            await orders.MarkInvoicedAsync(
                prepared.TenantId, prepared.OrderId, row.ProviderKey, row.Number!, InvoiceSupport.ExternalIdOf(row), row.CreatedBy, cancellationToken);
        }
        catch (DomainException)
        {
            prepared.OrderMarkFailed = true;
        }
    }
}
