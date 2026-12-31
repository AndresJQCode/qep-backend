using Modules.Hr.Application;

namespace Modules.Hr.UnitTests;

public sealed class HrDocumentKindPermissionsTests
{
    [Fact]
    public void ContractNeedsContractRead() =>
        Assert.Equal(["hr.contract.read"], HrDocumentKindPermissions.For(HrDocumentKind.Contract));

    [Fact]
    public void MedicalExamNeedsEmployeeReadAndMedicalRead() =>
        Assert.Equal(
            ["hr.employee.read", "hr.medical.read"],
            HrDocumentKindPermissions.For(HrDocumentKind.MedicalExam));

    [Fact]
    public void ResumeNeedsEmployeeRead() =>
        Assert.Equal(["hr.employee.read"], HrDocumentKindPermissions.For(HrDocumentKind.Resume));

    [Fact]
    public void AnUnknownKindFailsInsteadOfOpeningAccess() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => HrDocumentKindPermissions.For((HrDocumentKind)99));
}
