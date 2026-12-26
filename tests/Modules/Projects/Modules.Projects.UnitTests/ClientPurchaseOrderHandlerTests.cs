using BuildingBlocks.Application;
using Modules.Projects.Application;
using Modules.Projects.Domain;
using Modules.Tenancy.Application;

namespace Modules.Projects.UnitTests;

/// <summary>Las rutas de las órdenes de compra del cliente (tarjeta 664): el orden de los errores, la cobertura y la auditoría. El archivo, el
/// plan de cotización, el reloj y la base son dobles de borde. El candado y las carreras van contra Postgres.</summary>
public sealed class ClientPurchaseOrderHandlerTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-000000000001");
    private static readonly Guid MemberId = Guid.Parse("01900000-0000-7000-8000-000000000a01");
    private static readonly Guid QuotationId = Guid.Parse("01900000-0000-7000-8000-000000000f01");
    private static readonly Guid AdvanceId = Guid.Parse("01900000-0000-7000-8000-000000000b01");
    private static readonly Guid DeliveryId = Guid.Parse("01900000-0000-7000-8000-000000000b02");
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeProjectRepository _projects = new();
    private readonly FakeProjectsBillingPlanSource _plans = new();
    private readonly FakeProjectChargeRepository _charges = new();
    private readonly FakeClientPurchaseOrderRepository _orders = new();
    private readonly FakeProjectChargeNumberGenerator _numbers = new();
    private readonly FakeProjectsUnitOfWork _unitOfWork = new();
    private readonly FakeProjectsAuditPublisher _audit = new();
    private readonly FakeProjectBillingSettingsRepository _settings = new();
    private readonly FakeClientPurchaseOrderFiles _files = new();
    private readonly Project _project;

    public ClientPurchaseOrderHandlerTests()
    {
        _plans.Plans[QuotationId] = new ProjectsBillingPlan(
            ProjectBillingMode.Fixed, "COP", false,
            [
                new ProjectsBillingMilestone(
                    AdvanceId, "Anticipo", ProjectMilestoneTrigger.Approval, null, null, 40m, new ProjectsBillingAmounts(4000m, 4000m, 0m, 0m, null)),
                new ProjectsBillingMilestone(
                    DeliveryId, "Entrega", ProjectMilestoneTrigger.PhaseDelivery, Guid.CreateVersion7(), null, null,
                    new ProjectsBillingAmounts(5000m, 5000m, 0m, 0m, null)),
            ],
            null, [], null, null, 0);
        _project = Project.CreateFromQuotation(
            Tenant, "Portal", MemberId,
            new ProjectQuotationOrigin(QuotationId, "COT-0001", Guid.CreateVersion7(), "Verde Esencial S.A.S."),
            new QuotedScope([], [], string.Empty, string.Empty), null, Now);
        _projects.Add(_project);
    }

    private static FakeExecutionContext Context(params string[] permissions) =>
        new(Tenant, permissions.Length == 0 ? [ProjectsPermissions.BillingManage] : permissions);

    private ClientPurchaseOrderWriter Writer(IExecutionContext context) =>
        new(new FakeClock(Now), context, _unitOfWork, _orders, _charges, _numbers, _audit);

    private ProjectBillingPlanReader Reader() => new(_plans, new FakeTenantDefaultCurrency("COP"), new FakeProjectAddedMilestoneRepository());

    private CreateClientPurchaseOrderHandler CreateHandler(FakeExecutionContext? context = null)
    {
        context ??= Context();
        return new(
            context, new FakeTenantModules(), _projects, Reader(), _files, Writer(context), new CreateClientPurchaseOrderValidator(),
            new FakeClock(Now));
    }

    private VoidClientPurchaseOrderHandler VoidHandler()
    {
        var context = Context();
        return new(context, new FakeTenantModules(), _projects, Writer(context), new VoidClientPurchaseOrderValidator());
    }

    private SetProjectChargePurchaseOrderHandler SetHandler()
    {
        var context = Context();
        return new(
            context, new FakeTenantModules(), _projects, Writer(context),
            TestChargeComposer.Create(_charges, new FakeProjectsMemberDirectory(), plans: _plans, settings: _settings, orders: _orders));
    }

    private CreateClientPurchaseOrderRequest Request(
        string number = "OC-1", Guid[]? milestones = null, Guid[]? charges = null, Guid? file = null, bool withoutFile = false) =>
        new(number, new DateOnly(2026, 12, 1), 9_000m, milestones, charges, null, withoutFile ? null : file ?? _files.Available(Now));

    private Task<ClientPurchaseOrderDto> CreateAsync(CreateClientPurchaseOrderRequest request, FakeExecutionContext? context = null) =>
        CreateHandler(context).HandleAsync(new CreateClientPurchaseOrderCommand(Tenant, _project.Id, request), CancellationToken.None);

    private ProjectCharge Marked(Guid? milestoneId, long number = 1)
    {
        var charge = ProjectCharge.Mark(
            Tenant, _project.Id, number, milestoneId is null ? ProjectChargeKind.Support : ProjectChargeKind.Milestone, "Cobro", "COP",
            new ProjectChargeAmounts(100m, 100m, 0m, 0m), milestoneId, null, Now);
        _charges.Stored.Add(charge);
        return charge;
    }

    private static async Task<string> CodeOfAsync(Func<Task> action) => (await Assert.ThrowsAnyAsync<Exception>(action)) switch
    {
        ProjectsDomainException domain => domain.Code,
        ResourceNotFoundException notFound => notFound.Code,
        RequestForbiddenException => "403",
        FluentValidation.ValidationException => "validation.failed",
        var other => other.GetType().Name,
    };

    [Fact]
    public async Task TheErrorsComeInTheOrderOfTheContract()
    {
        var unknown = Guid.CreateVersion7();
        var otherProject = new CreateClientPurchaseOrderCommand(Tenant, unknown, Request(number: " "));

        Assert.Equal("403", await CodeOfAsync(() => CreateHandler(Context(ProjectsPermissions.Read))
            .HandleAsync(otherProject, CancellationToken.None)));
        Assert.Equal("validation.failed", await CodeOfAsync(() => CreateHandler().HandleAsync(otherProject, CancellationToken.None)));
        Assert.Equal("projects.project.not_found", await CodeOfAsync(() => CreateHandler().HandleAsync(
            new CreateClientPurchaseOrderCommand(Tenant, unknown, Request(milestones: [unknown], withoutFile: true)), CancellationToken.None)));
        Assert.Equal(
            "projects.milestone.not_found",
            await CodeOfAsync(() => CreateAsync(Request(milestones: [unknown], charges: [unknown], withoutFile: true))));
        Assert.Equal("projects.purchase_order.file_invalid", await CodeOfAsync(() => CreateAsync(Request(charges: [unknown], withoutFile: true))));
        Assert.Equal("projects.charge.not_found", await CodeOfAsync(() => CreateAsync(Request(charges: [unknown]))));
        var voided = Marked(AdvanceId);
        voided.Void("Error", InvoiceGates.Of(), Now);
        Assert.Equal("projects.charge.already_voided", await CodeOfAsync(() => CreateAsync(Request(charges: [voided.Id]))));
        await CreateAsync(Request(milestones: [DeliveryId]));
        Assert.Equal(
            "projects.purchase_order.already_covered", await CodeOfAsync(() => CreateAsync(Request(milestones: [DeliveryId]))));
        Assert.Equal("validation.failed", await CodeOfAsync(() => CreateAsync(Request(milestones: [AdvanceId]))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ClientPurchaseOrderFileState.NotFound)]
    [InlineData(ClientPurchaseOrderFileState.NotUploaded)]
    [InlineData(ClientPurchaseOrderFileState.Rejected)]
    [InlineData(ClientPurchaseOrderFileState.Available)]
    public async Task WhateverIsWrongWithTheFileIsTheSameError(ClientPurchaseOrderFileState? state)
    {
        Guid? file = null;
        if (state is { } wrong)
        {
            // El disponible está mal sólo por viejo: se subió hace 13 horas.
            file = _files.Seed(wrong, Now.AddHours(-13));
        }

        var error = await Assert.ThrowsAsync<ProjectsDomainException>(
            () => CreateAsync(Request(file: file, withoutFile: file is null)));

        Assert.Equal("projects.purchase_order.file_invalid", error.Code);
        Assert.Equal(["FileId"], error.FieldErrors.Keys);
        Assert.Empty(_orders.Stored);
    }

    [Fact]
    public async Task CoveringAMilestoneCoversItsLiveChargeAndTheOtherWayRound()
    {
        var advance = Marked(AdvanceId);
        var delivery = Marked(DeliveryId, 2);

        var byMilestone = await CreateAsync(Request("OC-1", milestones: [AdvanceId]));
        var byCharge = await CreateAsync(Request("OC-2", charges: [delivery.Id]));

        Assert.Equal([advance.Id], byMilestone.ChargeIds);
        Assert.Equal(byMilestone.Id, advance.PurchaseOrderId);
        Assert.Equal([DeliveryId], byCharge.MilestoneIds);
        Assert.Equal(byCharge.Id, delivery.PurchaseOrderId);
    }

    [Fact]
    public async Task EveryWriteLeavesItsAudit()
    {
        var advance = Marked(AdvanceId);
        var order = await CreateAsync(Request("OC-1", milestones: [AdvanceId]));
        var other = await CreateAsync(Request("OC-2"));
        await SetHandler().HandleAsync(
            new SetProjectChargePurchaseOrderCommand(Tenant, _project.Id, advance.Id, advance.Version, new SetProjectChargePurchaseOrderRequest(other.Id)),
            CancellationToken.None);
        await VoidHandler().HandleAsync(
            new VoidClientPurchaseOrderCommand(Tenant, _project.Id, other.Id, new VoidClientPurchaseOrderRequest("Error")), CancellationToken.None);

        Assert.Equal(
            [
                ("projects.charge.purchase_order_set", "charge", advance.Id.ToString()),
                ("projects.client_purchase_order.created", "client_purchase_order", order.Id.ToString()),
                ("projects.client_purchase_order.created", "client_purchase_order", other.Id.ToString()),
                ("projects.charge.purchase_order_set", "charge", advance.Id.ToString()),
                ("projects.charge.purchase_order_set", "charge", advance.Id.ToString()),
                ("projects.client_purchase_order.voided", "client_purchase_order", other.Id.ToString()),
            ],
            _audit.Entries.Select(entry => (entry.Action, entry.ResourceType, entry.ResourceId)));
        Assert.Equal(["purchaseOrderId"], _audit.ChangedFields[0]);
        Assert.Equal(["voidReason", "voidedAt"], _audit.ChangedFields[^1]);
    }

    [Fact]
    public async Task ARejectedWriteIsNotAudited()
    {
        await Assert.ThrowsAsync<ProjectsDomainException>(() => CreateAsync(Request(withoutFile: true)));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => CreateAsync(Request(charges: [Guid.CreateVersion7()])));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => VoidHandler().HandleAsync(
            new VoidClientPurchaseOrderCommand(Tenant, _project.Id, Guid.CreateVersion7(), new VoidClientPurchaseOrderRequest("Error")),
            CancellationToken.None));

        Assert.Empty(_audit.Entries);
    }
}

/// <summary>El archivo de la orden en memoria: cada uno se siembra con su estado y la hora en que se subió.</summary>
internal sealed class FakeClientPurchaseOrderFiles : IClientPurchaseOrderFiles
{
    private readonly Dictionary<Guid, ClientPurchaseOrderFile> _files = [];

    public Guid Seed(ClientPurchaseOrderFileState state, DateTimeOffset uploadedAt)
    {
        var id = Guid.CreateVersion7();
        _files[id] = state == ClientPurchaseOrderFileState.Available
            ? new ClientPurchaseOrderFile(state, "oc.pdf", uploadedAt)
            : new ClientPurchaseOrderFile(state, null, null);
        return id;
    }

    public Guid Available(DateTimeOffset uploadedAt) => Seed(ClientPurchaseOrderFileState.Available, uploadedAt);

    public Task<ClientPurchaseOrderUploadSession> OpenUploadAsync(
        Guid tenantId, Guid projectId, string name, string mimeType, long sizeBytes, CancellationToken cancellationToken) =>
        Task.FromResult(new ClientPurchaseOrderUploadSession(
            Guid.CreateVersion7(), new Uri("https://r2.example.co/staging/oc?signature=abc"), new Dictionary<string, string>()));

    public Task<ClientPurchaseOrderFile> CompleteAsync(
        Guid tenantId, Guid projectId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult(_files.GetValueOrDefault(fileId)
            ?? new ClientPurchaseOrderFile(ClientPurchaseOrderFileState.NotFound, null, null));

    public Task<Uri?> CreateDownloadUrlAsync(Guid tenantId, Guid projectId, Guid fileId, CancellationToken cancellationToken) =>
        Task.FromResult<Uri?>(new Uri($"https://r2.example.co/download/{fileId}"));
}
