using Modules.Pos.Domain;
using Modules.Tenancy.Application;

namespace Modules.Pos.Application;

internal static class PosSessionMapping
{
    public static IReadOnlyList<PosPaymentTotalResponse> PaymentTotals(CashSession session) =>
        ByMethod(session.CashTotal, session.CardTotal, session.TransferTotal);

    public static IReadOnlyList<PosPaymentTotalResponse> VoidedAfterClosePaymentTotals(CashSession session) =>
        ByMethod(
            session.VoidedAfterCloseCashTotal,
            session.VoidedAfterCloseCardTotal,
            session.VoidedAfterCloseTransferTotal);

    public static IReadOnlyList<PosPaymentTotalResponse> TipTotals(CashSession session) =>
        ByMethod(session.CashTipTotal, session.CardTipTotal, session.TransferTipTotal);

    public static IReadOnlyList<PosPaymentTotalResponse> VoidedAfterCloseTipTotals(CashSession session) =>
        ByMethod(
            session.VoidedAfterCloseCashTipTotal,
            session.VoidedAfterCloseCardTipTotal,
            session.VoidedAfterCloseTransferTipTotal);

    private static PosPaymentTotalResponse[] ByMethod(decimal cash, decimal card, decimal transfer) =>
    [
        new(nameof(PosPaymentMethod.Cash), cash),
        new(nameof(PosPaymentMethod.Card), card),
        new(nameof(PosPaymentMethod.Transfer), transfer),
    ];

    public static PosOpenSessionResponse ToOpenResponse(CashSession session, TenantCalendar calendar)
    {
        var openedLocal = calendar.ToLocal(session.OpenedAt);
        return new PosOpenSessionResponse(
            session.Id.Value,
            session.Status.ToString(),
            session.OpenedAt,
            openedLocal,
            DateOnly.FromDateTime(openedLocal.DateTime) < calendar.Today,
            new PosCompanyOption(session.CompanyId, session.CompanyName, session.CompanyTaxId, session.CompanyDocumentType),
            session.OpeningFloat,
            session.SalesCount,
            session.VoidedCount,
            session.SalesTotal,
            session.LiveExpectedCash,
            session.Version,
            PaymentTotals(session),
            session.Currency,
            TipTotals(session));
    }

    public static PosSessionSummaryResponse ToSummary(CashSession session, TenantCalendar calendar) =>
        new(
            session.Id.Value,
            session.Status.ToString(),
            session.CashierName,
            new PosCompanyHeader(session.CompanyName, session.CompanyTaxId, session.CompanyDocumentType),
            calendar.ToLocal(session.OpenedAt),
            session.ClosedAt is { } closedAt ? calendar.ToLocal(closedAt) : null,
            session.OpeningFloat,
            session.Currency,
            session.SalesCount,
            session.VoidedCount,
            session.SalesTotal,
            PaymentTotals(session),
            session.ExpectedCash ?? session.LiveExpectedCash,
            session.CountedCash,
            session.CashDifference,
            session.ClosingNote,
            session.VoidedAfterCloseCount,
            session.VoidedAfterCloseTotal,
            VoidedAfterClosePaymentTotals(session),
            TipTotals(session),
            VoidedAfterCloseTipTotals(session));
}
