using FluentValidation;
using Modules.Payroll.Domain;

namespace Modules.Payroll.Application;

/// <summary>
/// La forma del cuerpo del saldo inicial. Lo que depende de datos (contrato en la compañía, fecha futura o anterior al contrato)
/// lo decide el handler.
/// </summary>
public sealed class VacationBalanceRequestValidator : AbstractValidator<VacationBalanceRequest>
{
    public VacationBalanceRequestValidator()
    {
        RuleFor(request => request.CompanyId).NotNull().WithMessage("Elige la compañía.");
        RuleFor(request => request.InitialDays)
            .NotNull()
            .WithMessage("Escribe los días del saldo inicial.")
            .Must(days => days is null
                || (days >= 0m && days <= VacationBalance.MaxInitialDays && InputLimits.HasAtMostTwoDecimals(days.Value)))
            .WithMessage("El saldo inicial va de 0 a 360 días, con máximo 2 decimales.");
        RuleFor(request => request.AsOfDate).NotNull().WithMessage("Elige la fecha del saldo.");
    }
}
