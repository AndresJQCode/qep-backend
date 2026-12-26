using FluentValidation.Results;
using Modules.Quotations.Application;
using Modules.Quotations.Domain;

namespace Modules.Quotations.UnitTests;

/// <summary>
/// Texto libre ⇒ validador, aunque el dominio valide (CLAUDE.md): el 422 trae el campo. Las claves son la ruta CLR del
/// cuerpo; <c>ApiExceptionHandler</c> las baja a camelCase.
/// </summary>
public sealed class ProjectQuotationValidatorsTests
{
    private static readonly Guid Someone = Guid.CreateVersion7();

    private static CreateProjectQuotationRequest Valid() =>
        new(Someone, "Portal de pacientes", "Un portal para agendar citas", Someone, Someone, new DateOnly(2027, 2, 1));

    public static TheoryData<string, string> OutOfShape => new()
    {
        { "emptyName", "Name" },
        { "longName", "Name" },
        { "emptyRequest", "ClientRequest" },
        { "nullLead", "LeadMemberId" },
        { "emptyEstimator", "EstimatorMemberId" },
        { "emptyClient", "ClientId" },
    };

    [Theory]
    [MemberData(nameof(OutOfShape))]
    public async Task AHeaderOutOfShapeIsAValidationErrorOnItsField(string shape, string field)
    {
        var request = shape switch
        {
            "emptyName" => Valid() with { Name = "   " },
            "longName" => Valid() with { Name = new string('a', 201) },
            "emptyRequest" => Valid() with { ClientRequest = string.Empty },
            "nullLead" => Valid() with { LeadMemberId = null },
            "emptyEstimator" => Valid() with { EstimatorMemberId = Guid.Empty },
            "emptyClient" => Valid() with { ClientId = Guid.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new CreateProjectQuotationValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(field, Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task AValidHeaderPassesAndTheEditDoesNotAskForAClient()
    {
        var create = await new CreateProjectQuotationValidator().ValidateAsync(Valid(), TestContext.Current.CancellationToken);
        var update = await new UpdateProjectQuotationValidator().ValidateAsync(
            new UpdateProjectQuotationRequest("A", "B", Someone, Someone, null), TestContext.Current.CancellationToken);
        var edgeName = await new UpdateProjectQuotationValidator().ValidateAsync(
            new UpdateProjectQuotationRequest(new string('a', 200), new string('b', 4000), Someone, Someone, null),
            TestContext.Current.CancellationToken);

        Assert.True(create.IsValid, Describe(create));
        Assert.True(update.IsValid, Describe(update));
        Assert.True(edgeName.IsValid, Describe(edgeName));
    }

    [Fact]
    public async Task ARequestOverTheLimitIsAValidationErrorOnItsField()
    {
        var result = await new UpdateProjectQuotationValidator().ValidateAsync(
            new UpdateProjectQuotationRequest("A", new string('b', 4001), Someone, Someone, null),
            TestContext.Current.CancellationToken);

        Assert.Equal("ClientRequest", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task DuplicatingNeedsAKeyAndAValidNameAndCustomer()
    {
        var valid = new DuplicateProjectQuotationRequest(Guid.CreateVersion7(), null, null);

        async Task<string> FieldAsync(DuplicateProjectQuotationRequest request) =>
            Assert.Single((await new DuplicateProjectQuotationValidator()
                .ValidateAsync(request, TestContext.Current.CancellationToken)).Errors).PropertyName;

        Assert.Equal("ClientRequestId", await FieldAsync(valid with { ClientRequestId = null }));
        Assert.Equal("ClientRequestId", await FieldAsync(valid with { ClientRequestId = Guid.Empty }));
        Assert.Equal("Name", await FieldAsync(valid with { Name = " " }));
        Assert.Equal("Name", await FieldAsync(valid with { Name = new string('a', 201) }));
        Assert.Equal("CustomerId", await FieldAsync(valid with { CustomerId = Guid.Empty }));

        var onlyTheKey = await new DuplicateProjectQuotationValidator()
            .ValidateAsync(valid, TestContext.Current.CancellationToken);
        Assert.True(onlyTheKey.IsValid, Describe(onlyTheKey));
    }

    private static CreateProjectTaskRequest ValidTask() =>
        new(Someone, "Estimar alcance y horas", "Dos jornadas con el equipo", Someone, new DateOnly(2027, 1, 20), false);

    public static TheoryData<string, string> TaskOutOfShape => new()
    {
        { "noKey", "ClientRequestId" },
        { "emptyKey", "ClientRequestId" },
        { "emptyTitle", "Title" },
        { "longTitle", "Title" },
        { "longDetail", "Detail" },
        { "noAssignee", "AssigneeMemberId" },
        { "noIsEstimation", "IsEstimation" },
    };

    [Theory]
    [MemberData(nameof(TaskOutOfShape))]
    public async Task ATaskOutOfShapeIsAValidationErrorOnItsField(string shape, string field)
    {
        var request = shape switch
        {
            "noKey" => ValidTask() with { ClientRequestId = null },
            "emptyKey" => ValidTask() with { ClientRequestId = Guid.Empty },
            "emptyTitle" => ValidTask() with { Title = "  " },
            "longTitle" => ValidTask() with { Title = new string('a', 201) },
            "longDetail" => ValidTask() with { Detail = new string('d', 5001) },
            "noAssignee" => ValidTask() with { AssigneeMemberId = null },
            "noIsEstimation" => ValidTask() with { IsEstimation = null },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new CreateProjectTaskValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(field, Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task ATaskAtTheLimitsPasses()
    {
        var result = await new CreateProjectTaskValidator().ValidateAsync(
            ValidTask() with { Title = new string('a', 200), Detail = new string('d', 5000) },
            TestContext.Current.CancellationToken);
        var withoutDetail = await new CreateProjectTaskValidator().ValidateAsync(
            ValidTask() with { Detail = null, DueOn = null }, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
        Assert.True(withoutDetail.IsValid, Describe(withoutDetail));
    }

    // El alcance de un ítem completo: una fase con un ítem estimado y uno suelto, lo que cada caso de la teoría rompe en un punto.
    private static SaveProjectScopeRequest ValidScope() =>
        new(
            [
                new ProjectPlanPhaseRequest(
                    Guid.CreateVersion7(), "Diseño", false,
                    [new ProjectPlanItemRequest(Guid.CreateVersion7(), "Prototipo", "Detalle", [new(Someone, 4m)])])
            ],
            [new ProjectPlanItemRequest(Guid.CreateVersion7(), "Reunión", null, [new(Someone, 1.5m)])],
            "Supuestos",
            "Exclusiones");

    private static SaveProjectScopeRequest ScopeLasting(string? duration)
    {
        var scope = ValidScope();
        var phase = scope.Phases![0]!;
        return scope with
        {
            Phases =
            [
                duration is null
                    ? phase
                    : phase with { DurationBusinessDays = System.Text.Json.JsonDocument.Parse(duration).RootElement.Clone() }
            ]
        };
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    [InlineData("2.5")]
    [InlineData("\"5\"")]
    [InlineData("true")]
    public async Task ADurationOutOfShapeIsAValidationErrorOnItsPhase(string duration)
    {
        var result = await new ProjectPlanScopeValidator()
            .ValidateAsync(ScopeLasting(duration), TestContext.Current.CancellationToken);

        Assert.Equal("Phases[0].DurationBusinessDays", Assert.Single(result.Errors).PropertyName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("1")]
    [InlineData("1000")]
    public async Task AnAbsentNullOrValidDurationIsAccepted(string? duration)
    {
        var result = await new ProjectPlanScopeValidator()
            .ValidateAsync(ScopeLasting(duration), TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
    }

    public static TheoryData<string, string> ScopeOutOfShape => new()
    {
        { "thirtyOnePhases", "Phases" },
        { "threeHundredOneItems", "Items" },
        { "phaseWithoutId", "Phases[0].Id" },
        { "phaseWithoutOptional", "Phases[0].Optional" },
        { "longItemText", "Phases[0].Items[0].Text" },
        { "longItemDetail", "Items[0].Detail" },
        { "zeroHours", "Items[0].Estimates[0].Hours" },
        { "threeDecimalHours", "Items[0].Estimates[0].Hours" },
        { "repeatedRole", "Items[0].Estimates[1].RoleId" },
        { "repeatedRoleInPhase", "Phases[0].Items[0].Estimates[1].RoleId" },
        { "repeatedId", "Items[0].Id" },
        { "longAssumptions", "Assumptions" },
    };

    [Theory]
    [MemberData(nameof(ScopeOutOfShape))]
    public async Task AScopeOutOfShapeIsAValidationErrorOnItsPath(string shape, string path)
    {
        var valid = ValidScope();
        var phaseId = valid.Phases![0]!.Id!.Value;
        var request = shape switch
        {
            "thirtyOnePhases" => valid with
            {
                Phases = [.. Enumerable.Range(0, 31).Select(_ => new ProjectPlanPhaseRequest(Guid.CreateVersion7(), "F", false, []))],
                Items = [],
            },
            "threeHundredOneItems" => valid with
            {
                Phases = [],
                Items = [.. Enumerable.Range(0, 301).Select(_ => new ProjectPlanItemRequest(Guid.CreateVersion7(), "I", null, []))],
            },
            "phaseWithoutId" => valid with { Phases = [valid.Phases[0]! with { Id = null }] },
            "phaseWithoutOptional" => valid with { Phases = [valid.Phases[0]! with { Optional = null }] },
            "longItemText" => valid with
            {
                Phases = [valid.Phases[0]! with { Items = [valid.Phases[0]!.Items![0]! with { Text = new string('a', 2001) }] }],
            },
            "longItemDetail" => valid with { Items = [valid.Items![0]! with { Detail = new string('d', 4001) }] },
            "zeroHours" => valid with { Items = [valid.Items![0]! with { Estimates = [new(Someone, 0m)] }] },
            "threeDecimalHours" => valid with { Items = [valid.Items![0]! with { Estimates = [new(Someone, 1.005m)] }] },
            "repeatedRole" => valid with { Items = [valid.Items![0]! with { Estimates = [new(Someone, 1m), new(Someone, 2m)] }] },
            "repeatedRoleInPhase" => valid with
            {
                Phases = [valid.Phases[0]! with
                {
                    Items = [valid.Phases[0]!.Items![0]! with { Estimates = [new(Someone, 1m), new(Someone, 2m)] }],
                }],
            },
            "repeatedId" => valid with { Items = [valid.Items![0]! with { Id = phaseId }] },
            "longAssumptions" => valid with { Assumptions = new string('s', 4001) },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new ProjectPlanScopeValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(path, Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task AnEmptyPhaseNameAndAnEmptyItemTextAreSavedWhileTheEstimatorTypes()
    {
        var valid = ValidScope();
        var request = valid with
        {
            Phases = [valid.Phases![0]! with { Name = string.Empty, Items = [valid.Phases[0]!.Items![0]! with { Text = string.Empty }] }],
        };

        var result = await new ProjectPlanScopeValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
        Assert.True((await new ProjectPlanScopeValidator().ValidateAsync(ValidScope(), TestContext.Current.CancellationToken)).IsValid);
    }

    [Fact]
    public async Task AReturnNoteLongerThan2000IsAValidationError()
    {
        var validator = new ReturnToEstimationValidator();

        var tooLong = await validator.ValidateAsync(
            new ReturnToEstimationRequest(new string('n', 2001)), TestContext.Current.CancellationToken);
        var edge = await validator.ValidateAsync(
            new ReturnToEstimationRequest(new string('n', 2000)), TestContext.Current.CancellationToken);
        var withoutNote = await validator.ValidateAsync(
            new ReturnToEstimationRequest(null), TestContext.Current.CancellationToken);

        Assert.Equal("Note", Assert.Single(tooLong.Errors).PropertyName);
        Assert.True(edge.IsValid, Describe(edge));
        Assert.True(withoutNote.IsValid, Describe(withoutNote));
    }

    // Un precio completo: una fase con un ítem, una tarifa y un hito del cien por ciento; cada caso de la teoría rompe un punto.
    private static SaveProjectPricingRequest ValidPricing() =>
        new(
            "PerPhase",
            null,
            Someone,
            "Fixed",
            [new ProjectRoleRateRequest(Someone, 120_000m)],
            [new ProjectPhasePriceRequest(Someone, false, 1_000_000m)],
            [new ProjectItemPriceRequest(Guid.CreateVersion7(), null, null)],
            new ProjectSupportRequest(0, null, null),
            [new ProjectMilestoneRequest(Guid.CreateVersion7(), "Al aprobar", "Approval", null, null, "Percent", 100m)],
            null,
            null,
            "COP");

    private static ProjectMilestoneRequest Milestone(
        string? name = "Al aprobar", string? trigger = "Approval", Guid? phaseId = null, DateOnly? date = null,
        string? unit = "Percent", decimal? amount = 100m) =>
        new(Guid.CreateVersion7(), name, trigger, phaseId, date, unit, amount);

    public static TheoryData<string, string> PricingOutOfShape => new()
    {
        { "noMode", "PricingMode" },
        { "unknownMode", "PricingMode" },
        { "noBilling", "BillingMode" },
        { "negativePhasePrice", "Phases[0].Price" },
        { "threeDecimalsPrice", "Phases[0].Price" },
        { "negativeItemValue", "Items[0].Value" },
        { "negativeGlobal", "GlobalPrice" },
        { "thirtyOneMilestones", "Milestones" },
        { "emptyMilestoneName", "Milestones[0].Name" },
        { "longMilestoneName", "Milestones[0].Name" },
        { "unknownTrigger", "Milestones[0].Trigger" },
        { "phaseDeliveryWithoutPhase", "Milestones[0].PhaseId" },
        { "dateWithoutDate", "Milestones[0].Date" },
        { "percentZero", "Milestones[0].Amount" },
        { "percentOverAHundred", "Milestones[0].Amount" },
        { "amountZero", "Milestones[0].Amount" },
        { "negativeRate", "Rates[0].HourlyRate" },
        { "supportDaysOver", "Support.Days" },
        { "noCurrency", "PricesCurrency" },
    };

    [Theory]
    [MemberData(nameof(PricingOutOfShape))]
    public async Task APricingOutOfShapeIsAValidationErrorOnItsField(string shape, string field)
    {
        var valid = ValidPricing();
        var request = shape switch
        {
            "noMode" => valid with { PricingMode = null },
            "unknownMode" => valid with { PricingMode = "Mixed" },
            "noBilling" => valid with { BillingMode = null },
            "negativePhasePrice" => valid with { Phases = [new ProjectPhasePriceRequest(Someone, false, -1m)] },
            "threeDecimalsPrice" => valid with { Phases = [new ProjectPhasePriceRequest(Someone, false, 1.001m)] },
            "negativeItemValue" => valid with { Items = [new ProjectItemPriceRequest(Someone, null, -5m)] },
            "negativeGlobal" => valid with { GlobalPrice = -1m },
            "thirtyOneMilestones" => valid with { Milestones = [.. Enumerable.Range(0, 31).Select(_ => Milestone(amount: 1m))] },
            "emptyMilestoneName" => valid with { Milestones = [Milestone(name: "  ")] },
            "longMilestoneName" => valid with { Milestones = [Milestone(name: new string('a', 121))] },
            "unknownTrigger" => valid with { Milestones = [Milestone(trigger: "Whenever")] },
            "phaseDeliveryWithoutPhase" => valid with { Milestones = [Milestone(trigger: "PhaseDelivery")] },
            "dateWithoutDate" => valid with { Milestones = [Milestone(trigger: "Date")] },
            "percentZero" => valid with { Milestones = [Milestone(amount: 0m)] },
            "percentOverAHundred" => valid with { Milestones = [Milestone(amount: 100.001m)] },
            "amountZero" => valid with { Milestones = [Milestone(unit: "Amount", amount: 0m)] },
            "negativeRate" => valid with { Rates = [new ProjectRoleRateRequest(Someone, -1m)] },
            "supportDaysOver" => valid with { Support = new ProjectSupportRequest(3651, null, null) },
            "noCurrency" => valid with { PricesCurrency = " " },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(field, result.Errors.Select(error => error.PropertyName).Distinct().Single());
    }

    // El valor tal como llega en el cuerpo: un literal JSON, o vacío para el campo ausente.
    private static System.Text.Json.JsonElement Json(string? literal) =>
        literal is null ? default : System.Text.Json.JsonDocument.Parse(literal).RootElement.Clone();

    // Tarjeta 637, CA-1: el día de corte es un entero de 1 a 28 y sólo con «por lo ejecutado»; una sola falla, en su campo.
    [Theory]
    [InlineData("Executed", "0")]
    [InlineData("Executed", "29")]
    [InlineData("Executed", "-1")]
    [InlineData("Executed", "1.5")]
    [InlineData("Executed", "\"15\"")]
    [InlineData("Fixed", "15")]
    public async Task ACutDayOutOfItsRulesMarksCutDay(string billing, string cutDay)
    {
        var request = ValidPricing() with { BillingMode = billing, CutDay = Json(cutDay) };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("CutDay", Assert.Single(result.Errors).PropertyName);
    }

    [Fact]
    public async Task ACutDayWithAnUnknownBillingModeOnlyMarksBillingMode()
    {
        var request = ValidPricing() with { BillingMode = "Other", CutDay = Json("15") };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("BillingMode", Assert.Single(result.Errors).PropertyName);
    }

    // CA-2: exigir el anticipo sin un hito que se cobre al aprobar es un error de advanceRequired; sin hitos también.
    [Fact]
    public async Task RequiringAnAdvanceWithoutAnApprovalMilestoneMarksAdvanceRequired()
    {
        var closingOnly = ValidPricing() with
        {
            Milestones = [Milestone(trigger: "Closing")],
            AdvanceRequired = true
        };
        var none = ValidPricing() with { Milestones = [], AdvanceRequired = true };

        foreach (var request in new[] { closingOnly, none })
        {
            var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal("AdvanceRequired", Assert.Single(result.Errors).PropertyName);
        }
    }

    [Theory]
    [InlineData("Executed", "1", false)]
    [InlineData("Executed", "28", false)]
    [InlineData("Executed", "null", false)]
    [InlineData("Executed", null, false)]
    [InlineData("Fixed", "null", false)]
    [InlineData("Fixed", null, true)]
    [InlineData("Executed", null, true)]
    public async Task TermsWithinTheirRulesPass(string billing, string? cutDay, bool advanceRequired)
    {
        var request = ValidPricing() with { BillingMode = billing, CutDay = Json(cutDay), AdvanceRequired = advanceRequired };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
    }

    [Fact]
    public async Task NotRequiringAnAdvancePassesWithoutMilestones()
    {
        var request = ValidPricing() with { Milestones = [], AdvanceRequired = false };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
    }

    [Fact]
    public async Task APricingAtTheLimitsPasses()
    {
        var request = ValidPricing() with
        {
            Phases = [new ProjectPhasePriceRequest(Someone, true, 999_999_999_999.99m)],
            Rates = [new ProjectRoleRateRequest(Someone, 999_999_999_999.99m)],
            Support = new ProjectSupportRequest(3650, 2_000_000m, Someone),
            Milestones =
            [
                .. Enumerable.Range(0, 30).Select(_ => Milestone(name: new string('a', 120), amount: 0.01m)),
            ]
        };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
    }

    [Fact]
    public async Task ARepeatedPhaseItemRoleOrMilestoneIsMarked()
    {
        var phase = Guid.CreateVersion7();
        var request = ValidPricing() with
        {
            Rates = [new ProjectRoleRateRequest(Someone, 1m), new ProjectRoleRateRequest(Someone, 2m)],
            Phases = [new ProjectPhasePriceRequest(phase, false, 1m), new ProjectPhasePriceRequest(phase, false, 1m)],
            Items = [new ProjectItemPriceRequest(phase, null, null), new ProjectItemPriceRequest(phase, null, null)],
        };

        var result = await new ProjectPricingValidator().ValidateAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(["Items[1].Id", "Phases[1].Id", "Rates[1].RoleId"], result.Errors.Select(error => error.PropertyName).Order());
    }

    [Theory]
    [InlineData(null, true, "ShowPhasePrices")]
    [InlineData(true, null, "ShowHours")]
    public async Task AClientViewNeedsBothFlags(bool? showPhasePrices, bool? showHours, string field)
    {
        var validator = new ProjectClientViewValidator();

        var invalid = await validator.ValidateAsync(
            new SaveProjectClientViewRequest(showPhasePrices, showHours), TestContext.Current.CancellationToken);
        var valid = await validator.ValidateAsync(
            new SaveProjectClientViewRequest(false, true), TestContext.Current.CancellationToken);

        Assert.Equal(field, Assert.Single(invalid.Errors).PropertyName);
        Assert.True(valid.IsValid, Describe(valid));
    }

    private static ApproveProjectQuotationRequest ValidApproval() =>
        new(new DateOnly(2026, 12, 15), "Phone", []);

    [Fact]
    public async Task ApproveRequiresDateChannelAndPhases()
    {
        var validator = new ApproveProjectQuotationValidator();
        var repeated = Guid.CreateVersion7();

        async Task<string> FieldOfAsync(ApproveProjectQuotationRequest request) =>
            Assert.Single((await validator.ValidateAsync(request, TestContext.Current.CancellationToken)).Errors).PropertyName;

        Assert.Equal("ApprovedOn", await FieldOfAsync(ValidApproval() with { ApprovedOn = null }));
        Assert.Equal("Channel", await FieldOfAsync(ValidApproval() with { Channel = null }));
        Assert.Equal("Channel", await FieldOfAsync(ValidApproval() with { Channel = "Link" }));
        Assert.Equal("Channel", await FieldOfAsync(ValidApproval() with { Channel = "Fax" }));
        Assert.Equal("Channel", await FieldOfAsync(ValidApproval() with { Channel = "2" }));
        // Enum.TryParse acepta listas con coma: "Phone,Meeting" daría un medio y "Meeting,Email" un valor sin nombre.
        Assert.Equal("Channel", await FieldOfAsync(ValidApproval() with { Channel = "Phone,Meeting" }));
        Assert.Equal("Channel", await FieldOfAsync(ValidApproval() with { Channel = "Meeting,Email" }));
        Assert.Equal("AcceptedOptionalPhaseIds", await FieldOfAsync(ValidApproval() with { AcceptedOptionalPhaseIds = null }));
        Assert.Equal("AcceptedOptionalPhaseIds", await FieldOfAsync(ValidApproval() with { AcceptedOptionalPhaseIds = [Guid.Empty] }));
        Assert.Equal("AcceptedOptionalPhaseIds", await FieldOfAsync(ValidApproval() with { AcceptedOptionalPhaseIds = [repeated, repeated] }));
        Assert.Equal(
            "AcceptedOptionalPhaseIds",
            await FieldOfAsync(ValidApproval() with
            {
                AcceptedOptionalPhaseIds = [.. Enumerable.Range(0, ProjectPlanLimits.Phases + 1).Select(_ => Guid.CreateVersion7())]
            }));
    }

    [Theory]
    [InlineData("Phone")]
    [InlineData("Meeting")]
    [InlineData("WhatsApp")]
    [InlineData("Email")]
    [InlineData("Other")]
    public async Task EveryMeansOfAPersonPasses(string channel)
    {
        var result = await new ApproveProjectQuotationValidator().ValidateAsync(
            ValidApproval() with { Channel = channel, AcceptedOptionalPhaseIds = [Guid.CreateVersion7()] },
            TestContext.Current.CancellationToken);

        Assert.True(result.IsValid, Describe(result));
    }

    private static string Describe(ValidationResult result) =>
        string.Join("; ", result.Errors.Select(error => $"{error.PropertyName}: {error.ErrorMessage}"));
}
