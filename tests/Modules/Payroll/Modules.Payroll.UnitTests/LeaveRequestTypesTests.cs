using Modules.Payroll.Domain;

namespace Modules.Payroll.UnitTests;

/// <summary>Las reglas por tipo de solicitud (spec 2026-12-14).</summary>
public sealed class LeaveRequestTypesTests
{
    [Theory]
    [InlineData(LeaveRequestType.GeneralIllness, AbsenceType.GeneralIllness)]
    [InlineData(LeaveRequestType.WorkAccident, AbsenceType.WorkAccident)]
    [InlineData(LeaveRequestType.Maternity, AbsenceType.Maternity)]
    [InlineData(LeaveRequestType.Paternity, AbsenceType.Paternity)]
    [InlineData(LeaveRequestType.PaidLeave, AbsenceType.PaidLeave)]
    [InlineData(LeaveRequestType.UnpaidLeave, AbsenceType.UnpaidLeave)]
    public void EachAbsenceTypeMapsToTheAbsenceOfTheSameName(LeaveRequestType type, AbsenceType expected)
    {
        Assert.True(LeaveRequestTypes.IsAbsence(type));
        Assert.Equal(expected, LeaveRequestTypes.AbsenceTypeOf(type));
    }

    [Fact]
    public void AVacationIsNotAnAbsence()
    {
        Assert.False(LeaveRequestTypes.IsAbsence(LeaveRequestType.Vacation));
        Assert.Throws<ArgumentException>(() => LeaveRequestTypes.AbsenceTypeOf(LeaveRequestType.Vacation));
    }

    [Fact]
    public void ACompensatedVacationIsNotAnAbsence()
    {
        Assert.False(LeaveRequestTypes.IsAbsence(LeaveRequestType.CompensatedVacation));
        Assert.True(LeaveRequestTypes.IsCompensation(LeaveRequestType.CompensatedVacation));
        Assert.False(LeaveRequestTypes.RequiresAttachment(LeaveRequestType.CompensatedVacation));
        Assert.False(LeaveRequestTypes.CanBeExtension(LeaveRequestType.CompensatedVacation));
        Assert.Throws<ArgumentException>(() => LeaveRequestTypes.AbsenceTypeOf(LeaveRequestType.CompensatedVacation));
    }

    [Theory]
    [InlineData(LeaveRequestType.GeneralIllness, true)]
    [InlineData(LeaveRequestType.WorkAccident, true)]
    [InlineData(LeaveRequestType.Maternity, true)]
    [InlineData(LeaveRequestType.Paternity, true)]
    [InlineData(LeaveRequestType.PaidLeave, false)]
    [InlineData(LeaveRequestType.UnpaidLeave, false)]
    [InlineData(LeaveRequestType.Vacation, false)]
    [InlineData(LeaveRequestType.CompensatedVacation, false)]
    public void TheAttachmentIsRequiredForIllnessesAndBirths(LeaveRequestType type, bool expected) =>
        Assert.Equal(expected, LeaveRequestTypes.RequiresAttachment(type));

    [Theory]
    [InlineData(LeaveRequestType.GeneralIllness, true)]
    [InlineData(LeaveRequestType.WorkAccident, true)]
    [InlineData(LeaveRequestType.Maternity, false)]
    [InlineData(LeaveRequestType.Paternity, false)]
    [InlineData(LeaveRequestType.PaidLeave, false)]
    [InlineData(LeaveRequestType.UnpaidLeave, false)]
    [InlineData(LeaveRequestType.Vacation, false)]
    [InlineData(LeaveRequestType.CompensatedVacation, false)]
    public void OnlyAnIllnessOrAWorkAccidentCanBeAnExtension(LeaveRequestType type, bool expected) =>
        Assert.Equal(expected, LeaveRequestTypes.CanBeExtension(type));
}
