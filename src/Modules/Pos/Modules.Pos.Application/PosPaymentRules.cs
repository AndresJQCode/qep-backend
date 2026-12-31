using FluentValidation;
using Modules.Pos.Domain;

namespace Modules.Pos.Application;

/// <summary>Las reglas de forma de los pagos, iguales en el mostrador y al cobrar una mesa (spec 911).</summary>
internal static class PosPaymentRules
{
    private static readonly string[] Methods =
        [nameof(PosPaymentMethod.Cash), nameof(PosPaymentMethod.Card), nameof(PosPaymentMethod.Transfer)];

    public static IRuleBuilderOptions<T, IReadOnlyList<PosPaymentRequest>> WithinPaymentLimit<T>(
        this IRuleBuilder<T, IReadOnlyList<PosPaymentRequest>> rule) =>
        rule.NotEmpty()
            .Must(payments => payments is null || payments.Count <= PosLimits.MaxPayments)
            .WithMessage("A sale cannot have more than 5 payments.");

    public static void Add(InlineValidator<PosPaymentRequest> payment)
    {
        payment.RuleFor(value => value.Method)
            .Must(method => Methods.Contains(method, StringComparer.Ordinal))
            .WithMessage("The method must be Cash, Card or Transfer.");
        payment.When(value => value.Method == nameof(PosPaymentMethod.Cash), () =>
        {
            // En Cash el Amount lo calcula el servidor (spec, decisión 41).
            payment.RuleFor(value => value.Amount).Null().WithMessage("A cash payment carries only tendered.");
            payment.RuleFor(value => value.Tendered).NotNull()
                .InclusiveBetween(0m, PosLimits.MaxCashAmount)
                .Must(tendered => tendered is null || PosLimits.HasValidScale(tendered.Value))
                .WithMessage("The tendered cash accepts at most 2 decimals.");
            // Decisión P11.
            payment.RuleFor(value => value.Reference).Null().WithMessage("A cash payment has no reference.");
        }).Otherwise(() =>
        {
            payment.RuleFor(value => value.Amount).NotNull().GreaterThan(0m)
                .Must(amount => amount is null || PosLimits.HasValidScale(amount.Value))
                .WithMessage("The amount accepts at most 2 decimals.");
            payment.RuleFor(value => value.Tendered).Null().WithMessage("Only cash carries tendered.");
            payment.RuleFor(value => value.Reference).MaximumLength(PosLimits.ReferenceMaxLength);
        });
    }
}
