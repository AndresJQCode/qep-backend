using Modules.Hr.Application;
using Modules.Hr.Domain;

namespace Modules.Hr.UnitTests;

/// <summary>
/// Spec 2026-11-28 («Diseño propuesto», 1): lo que cada camino de Hr suelta y lo que avisa a Storage. Las decisiones de los cuatro
/// handlers (reemplazar o quitar un PDF, quitar el PDF de un examen, borrar un examen, borrar un empleado) salen de estas reglas
/// puras; un camino que no suelta nada no publica nada.
/// </summary>
public sealed class HrReleasedFilesTests
{
    private static readonly Guid Tenant = HrTestData.TenantId;
    private static readonly DateTimeOffset Now = HrTestData.Now;

    private sealed class RecordingReleases : IHrDocumentReleases
    {
        public List<(Guid TenantId, Guid[] FileIds, DateTimeOffset OccurredAt)> Published { get; } = [];

        public void Publish(Guid tenantId, IReadOnlyCollection<Guid> fileIds, DateTimeOffset occurredAt) =>
            Published.Add((tenantId, [.. fileIds], occurredAt));
    }

    private static MedicalExam Exam(Guid? fileId)
    {
        var exam = MedicalExam.Create(
            MedicalExamId.New(), Tenant, EmployeeId.New(), MedicalExamType.Periodic, new DateOnly(2026, 11, 10), HrTestData.Today,
            null, null, null, null, Now);
        exam.SetDocument(fileId, Now);
        return exam;
    }

    [Fact]
    public void ReplacingAFileReleasesThePreviousOne()
    {
        var before = Guid.NewGuid();

        Assert.Equal([before], HrReleasedFiles.Replaced(before, Guid.NewGuid()));
    }

    [Fact]
    public void RemovingAFileReleasesThePreviousOne()
    {
        var before = Guid.NewGuid();

        Assert.Equal([before], HrReleasedFiles.Replaced(before, null));
    }

    [Fact]
    public void AttachingTheFirstFileReleasesNothing()
    {
        Assert.Empty(HrReleasedFiles.Replaced(null, Guid.NewGuid()));
        Assert.Empty(HrReleasedFiles.Replaced(null, null));
    }

    [Fact]
    public void SettingTheSameFileAgainReleasesNothing()
    {
        var file = Guid.NewGuid();

        Assert.Empty(HrReleasedFiles.Replaced(file, file));
    }

    [Fact]
    public void DeletingAnExamReleasesItsFileOnlyIfItHasOne()
    {
        var file = Guid.NewGuid();

        Assert.Equal([file], HrReleasedFiles.OfExam(Exam(file)));
        Assert.Empty(HrReleasedFiles.OfExam(Exam(null)));
    }

    [Fact]
    public void DeletingAnEmployeeReleasesEveryFileOfTheContractItsRecordsAndItsExams()
    {
        var employee = HrTestData.Hire();
        var contract = employee.Contracts[0];
        var contractFile = Guid.NewGuid();
        var salaryFile = Guid.NewGuid();
        var assignmentFile = Guid.NewGuid();
        var examFile = Guid.NewGuid();
        employee.SetContractDocument(contract.Id, new DocumentRef(contractFile, "contrato.pdf"), Now);
        employee.SetSalaryDocument(contract.Id, contract.Salaries[0].Id, new DocumentRef(salaryFile, "salario.pdf"), Now);
        employee.SetAssignmentDocument(contract.Id, contract.Assignments[0].Id, new DocumentRef(assignmentFile, "cargo.pdf"), Now);

        var released = HrReleasedFiles.OfEmployee(employee, [Exam(examFile), Exam(null)]);

        Assert.Equal(
            new[] { contractFile, salaryFile, assignmentFile, examFile }.OrderBy(id => id),
            released.OrderBy(id => id));
    }

    [Fact]
    public void DeletingAnEmployeeWithoutFilesReleasesNothing() =>
        Assert.Empty(HrReleasedFiles.OfEmployee(HrTestData.Hire(), []));

    [Fact]
    public void DeletingAnEmployeeReleasesItsResume()
    {
        var withBoth = HrTestData.Hire();
        var contractFile = Guid.NewGuid();
        var resumeFile = Guid.NewGuid();
        withBoth.SetContractDocument(withBoth.Contracts[0].Id, new DocumentRef(contractFile, "contrato.pdf"), Now);
        withBoth.SetResume(new DocumentRef(resumeFile, "hoja.pdf"), Now);
        var onlyResume = HrTestData.Hire();
        var onlyResumeFile = Guid.NewGuid();
        onlyResume.SetResume(new DocumentRef(onlyResumeFile, "hoja.pdf"), Now);

        Assert.Equal(
            new[] { contractFile, resumeFile }.OrderBy(id => id),
            HrReleasedFiles.OfEmployee(withBoth, []).OrderBy(id => id));
        Assert.Equal([onlyResumeFile], HrReleasedFiles.OfEmployee(onlyResume, []));
    }

    [Fact]
    public void ACallThatReleasesNothingPublishesNothing()
    {
        var releases = new RecordingReleases();

        releases.PublishIfAny(Tenant, [], Now);

        Assert.Empty(releases.Published);
    }

    [Fact]
    public void ACallThatReleasesFilesPublishesThemOnceInTheSameEvent()
    {
        var releases = new RecordingReleases();
        var files = new[] { Guid.NewGuid(), Guid.NewGuid() };

        releases.PublishIfAny(Tenant, files, Now);

        var published = Assert.Single(releases.Published);
        Assert.Equal((Tenant, Now), (published.TenantId, published.OccurredAt));
        Assert.Equal(files, published.FileIds);
    }
}
