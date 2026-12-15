using BuildingBlocks.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Modules.Integrations.Domain;
using Modules.Invoicing.Application;
using Modules.Invoicing.Domain;
using Modules.Invoicing.Infrastructure.Persistence;
using Modules.Siigo.Application.Invoicing;
using Modules.Siigo.Application.Settings;
using Modules.Siigo.Domain;
using Modules.Siigo.Infrastructure.Persistence;

namespace Bootstrapper;

/// <summary>
/// Spec 2026-12-15 §2: Siigo como proveedor de facturación electrónica. Invoicing no referencia Siigo ni Siigo a Invoicing
/// (<c>InvoicingLayerTests</c>, <c>SiigoLayerTests</c>): este adaptador de Bootstrapper une los dos puertos.
///
/// **Reflejar la asignación corre sobre la conexión y la transacción del <see cref="InvoicingDbContext"/> del scope**: el
/// <see cref="SiigoDbContext"/> se enrola en ellas, como en <c>SiigoCredentialChangeGuard</c>, así que la asignación, su auditoría y el
/// espejo en <c>siigo.settings.company_id</c> (con la suya) confirman juntos o ninguno queda. Se hace en un scope hijo, con su propio
/// <see cref="SiigoDbContext"/>: después del commit, un contexto enrolado apunta a una transacción terminada y ninguna lectura posterior
/// del scope de la petición (armar la respuesta) debe usarlo.
///
/// **Emitir, sellar, consultar y pedir el PDF** delegan en <see cref="SiigoInvoicingOperations"/> (lo de Siigo) y este adaptador sólo
/// traduce sus records a los del puerto: <c>InvoiceTimings</c>, <c>InvoicePreparation</c>, <c>InvoiceSendResult</c>… La conexión que no
/// se puede usar (409 <c>siigo.connection_unavailable</c> de Siigo) sale como <see cref="InvoicingConnectionUnavailableException"/>, con
/// su mensaje, antes de cualquier llamada a Siigo.
/// </summary>
internal sealed class SiigoInvoicingProvider(
    SiigoInvoicingFacts facts,
    SiigoInvoicingOperations operations,
    InvoicingDbContext invoicing,
    IServiceScopeFactory scopeFactory) : IInvoicingProvider
{
    public string Key => IntegrationProviders.Siigo.Key;

    public string Name => IntegrationProviders.Siigo.DisplayName;

    public async Task<IReadOnlyList<InvoicingConnectionRef>> ListConnectionsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        [
            .. (await facts.ListConnectionsAsync(tenantId, cancellationToken))
                .Select(connection => new InvoicingConnectionRef(connection.Id, connection.Name)),
        ];

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> MissingStepsAsync(
        Guid tenantId, IReadOnlyCollection<Guid> connectionIds, CancellationToken cancellationToken) =>
        await facts.MissingStepsAsync(tenantId, connectionIds, cancellationToken);

    public async Task<IReadOnlyList<InvoicingOpenInvoice>> ListOpenInvoicesAsync(
        Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        [
            .. (await facts.ListOpenInvoicesAsync(tenantId, connectionId, cancellationToken))
                .Select(invoice => new InvoicingOpenInvoice(invoice.OrderId, invoice.OrderNumber, ToInvoicingStatus(invoice.Status))),
        ];

    private static InvoicingOpenInvoiceStatus ToInvoicingStatus(SiigoOpenInvoiceStatus status) => status switch
    {
        SiigoOpenInvoiceStatus.Sending => InvoicingOpenInvoiceStatus.Sending,
        SiigoOpenInvoiceStatus.ToConfirm => InvoicingOpenInvoiceStatus.ToConfirm,
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    public async Task ApplyAssignmentAsync(InvoicingAssignmentChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var transaction = invoicing.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Mirroring the assignment must run inside the Invoicing transaction.");

        await using var scope = scopeFactory.CreateAsyncScope();
        var siigo = scope.ServiceProvider.GetRequiredService<SiigoDbContext>();
        siigo.Database.SetDbConnection(invoicing.Database.GetDbConnection(), contextOwnsConnection: false);
        await siigo.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
        await scope.ServiceProvider.GetRequiredService<SiigoCompanyMirror>().ApplyAsync(
            change.TenantId,
            change.CompanyId,
            change.ActorId,
            change.ReleasedConnectionId,
            change.AssignedConnectionId,
            cancellationToken);
    }

    public InvoiceTimings Timings { get; } = new(
        SiigoInvoicingTimings.Value.SafeResendWindow,
        SiigoInvoicingTimings.Value.SendLease,
        SiigoInvoicingTimings.Value.MissingResolutionDelay);

    public async Task<InvoicePreparation> PrepareAsync(InvoicePreparationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var payments = request.Payments
            .Select(choice => new SiigoPaymentOverride(ToSiigo(choice.Kind), choice.ProofId, choice.ProviderPaymentTypeId))
            .ToList();
        var mode = request.Mode == InvoicePreparationMode.Issue ? SiigoPreparationMode.Issue : SiigoPreparationMode.Check;

        var preparation = await Translating(
            () => operations.PrepareAsync(request.TenantId, request.ConnectionId, request.OrderId, payments, mode, cancellationToken));
        return preparation switch
        {
            SiigoPreparation.Ready ready => new InvoicePreparation.Ready(
                [.. ready.Drafts.Select(draft => new PreparedInvoice(ToInvoicing(draft.Kind), draft.Request.Json, draft.Total))]),
            SiigoPreparation.NotReady notReady => new InvoicePreparation.NotReady(
                [.. notReady.Missing.Select(missing => new InvoiceMissing(missing.Code, missing.Reference, missing.Label))]),
            SiigoPreparation.TotalsMismatch mismatch => new InvoicePreparation.TotalsMismatch(mismatch.QepTotal, mismatch.ComputedTotal),
            SiigoPreparation.Refused refused => new InvoicePreparation.Refused(refused.Reason switch
            {
                SiigoPreparationRefusal.CurrencyUnsupported => InvoicePreparationRefusal.CurrencyUnsupported,
                SiigoPreparationRefusal.NotConfigured => InvoicePreparationRefusal.NotConfigured,
                _ => throw new ArgumentOutOfRangeException(nameof(request), refused.Reason, null),
            }),
            _ => throw new InvalidOperationException("Unknown preparation."),
        };
    }

    public async Task<InvoiceSendResult> SendAsync(InvoiceSendRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var result = await Translating(
            () => operations.SendAsync(request.TenantId, request.ConnectionId, request.Payload, request.IdempotencyKey, cancellationToken));
        return result switch
        {
            SiigoSendResult.Created created => new InvoiceSendResult.Created(created.Id, created.Number, created.Total, created.Cufe),
            SiigoSendResult.Rejected rejected => new InvoiceSendResult.Rejected(
                rejected.Kind switch
                {
                    SiigoRejectionKind.Data => InvoiceRejection.Data,
                    SiigoRejectionKind.PaymentsTotal => InvoiceRejection.PaymentsTotal,
                    SiigoRejectionKind.ProviderOutage => InvoiceRejection.ProviderOutage,
                    SiigoRejectionKind.CredentialsRejected => InvoiceRejection.CredentialsRejected,
                    _ => throw new ArgumentOutOfRangeException(nameof(request), rejected.Kind, null),
                },
                rejected.Detail,
                rejected.ExpectedPaymentsTotal,
                rejected.AdjustedPayload),
            SiigoSendResult.NoAnswer noAnswer => new InvoiceSendResult.NoAnswer(ToInvoicing(noAnswer.Reason), noAnswer.MayHaveLeft),
            _ => throw new InvalidOperationException("Unknown send result."),
        };
    }

    public async Task<InvoiceStampResult> SendToTaxAuthorityAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var result = await Translating(
            () => operations.StampAsync(invoice.TenantId, invoice.ConnectionId, invoice.ProviderInvoiceId, cancellationToken));
        return result switch
        {
            SiigoStampResult.Stamped stamped => new InvoiceStampResult.Stamped(stamped.Cufe),
            SiigoStampResult.Rejected rejected => new InvoiceStampResult.Rejected(rejected.ErrorCode, rejected.ErrorDetail),
            SiigoStampResult.NoAnswer => new InvoiceStampResult.NoAnswer(InvoiceNoAnswerReason.Unavailable),
            _ => throw new InvalidOperationException("Unknown stamp result."),
        };
    }

    public async Task<InvoiceLookupResult> LookupAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var result = await Translating(
            () => operations.LookupAsync(invoice.TenantId, invoice.ConnectionId, invoice.ProviderInvoiceId, cancellationToken));
        return result switch
        {
            SiigoLookupResult.Found found => new InvoiceLookupResult.Found(found.Annulled, found.AcceptedByTaxAuthority, []),
            SiigoLookupResult.Deleted => new InvoiceLookupResult.Deleted(),
            SiigoLookupResult.Unrecognized unrecognized => new InvoiceLookupResult.Unrecognized(unrecognized.Status),
            _ => throw new InvalidOperationException("Unknown lookup result."),
        };
    }

    public async Task<InvoicePdf> GetPdfAsync(InvoiceProviderRef invoice, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var content = await Translating(
            () => operations.GetPdfAsync(invoice.TenantId, invoice.ConnectionId, invoice.ProviderInvoiceId, cancellationToken));
        return new InvoicePdf(content);
    }

    // Una conexión que no se puede usar es 409 de Siigo; para Invoicing es la suya, con el mismo motivo en el mensaje. Y el comprobante
    // que no es del pedido, que el armador lanza con su código de Siigo, sale con el de Invoicing: Invoicing no conoce los códigos de
    // Siigo. Es una traducción en el borde: cualquier otra excepción sube tal cual.
    private static async Task<T> Translating<T>(Func<Task<T>> operation)
    {
        try
        {
            return await operation();
        }
        catch (ResourceConflictException exception) when (exception.Code == SiigoErrorCodes.ConnectionUnavailable)
        {
            throw new InvoicingConnectionUnavailableException(exception.Message, exception);
        }
        catch (SiigoDomainException exception) when (exception.Code == SiigoErrorCodes.InvoicePaymentsMismatch)
        {
            throw new InvoicingDomainException(InvoicingErrorCodes.InvoicePaymentsMismatch, exception.Message);
        }
    }

    private static SiigoInvoiceKind ToSiigo(InvoiceKind kind) => kind switch
    {
        InvoiceKind.Order => SiigoInvoiceKind.Order,
        InvoiceKind.Freight => SiigoInvoiceKind.Freight,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static InvoiceKind ToInvoicing(SiigoInvoiceKind kind) => kind switch
    {
        SiigoInvoiceKind.Order => InvoiceKind.Order,
        SiigoInvoiceKind.Freight => InvoiceKind.Freight,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static InvoiceNoAnswerReason ToInvoicing(SiigoNoAnswerReason reason) => reason switch
    {
        SiigoNoAnswerReason.Timeout => InvoiceNoAnswerReason.Timeout,
        SiigoNoAnswerReason.Network => InvoiceNoAnswerReason.Network,
        SiigoNoAnswerReason.RateLimited => InvoiceNoAnswerReason.RateLimited,
        SiigoNoAnswerReason.Unavailable => InvoiceNoAnswerReason.Unavailable,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };
}
