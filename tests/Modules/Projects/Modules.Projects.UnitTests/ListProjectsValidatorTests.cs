using FluentValidation;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Projects.Application;
using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

public sealed class ListProjectsValidatorTests
{
    private readonly ListProjectsValidator _validator = new();

    private IEnumerable<string> ErrorFields(string? search) =>
        _validator.Validate(new ListProjectsQuery(Guid.NewGuid(), null, search, null, null)).Errors.Select(error => error.PropertyName);

    [Fact]
    public void ASearchOf201CharactersFailsOnSearchAndOneOf200OrNoneOrBlankPasses()
    {
        Assert.Equal(["Search"], ErrorFields(new string('a', 201)));
        Assert.Empty(ErrorFields(new string('a', 200)));
        Assert.Empty(ErrorFields(null));
        Assert.Empty(ErrorFields("  "));
    }

    [Fact]
    public async Task TheHandlerRejectsATooLongSearchWithAValidationExceptionBeforeReadingProjects()
    {
        var tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
        var projects = new FakeProjectRepository();
        var handler = new ListProjectsHandler(
            new FakeExecutionContext(tenant, ProjectsPermissions.Read),
            new FakeTenantModules(),
            projects,
            new FakeProjectsMemberDirectory(),
            new FakeProjectsQuotationSource(),
            TestAdvanceReader.Create(),
            new ProjectBillingPlanReader(
                new FakeProjectsBillingPlanSource(), new FakeTenantDefaultCurrency(), new FakeProjectAddedMilestoneRepository()),
            new FakeTenantClock(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)),
            new FakeTimeEntryRepository(),
            _validator,
            NullLogger<ListProjectsHandler>.Instance);

        var failure = await Assert.ThrowsAsync<ValidationException>(() =>
            handler.HandleAsync(new ListProjectsQuery(tenant, null, new string('a', 201), null, null), CancellationToken.None));

        Assert.Equal(["Search"], failure.Errors.Select(error => error.PropertyName));
    }
}
