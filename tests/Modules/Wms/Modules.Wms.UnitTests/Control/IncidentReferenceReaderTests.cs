using System.Reflection;
using Modules.Wms.Application;
using Modules.Wms.Domain.Control;
using Modules.Wms.Domain.Inventory;
using Modules.Wms.Domain.Tasks;
using Modules.Wms.Domain.Warehousing;

namespace Modules.Wms.UnitTests.Control;

/// <summary>Lo que la ficha de una novedad enlaza (spec 2026-11-28): la URL de cada foto y el número y estado del ajuste y del conteo.
/// El lector mira lo que el tenant tiene: un id que no se encuentra deja el campo en nulo y no rompe la ficha.</summary>
public sealed class IncidentReferenceReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeEvidence(Dictionary<Guid, string> urls) : IWmsEvidenceLookup
    {
        public int ReadCalls { get; private set; }

        public Task<IReadOnlySet<Guid>> FindEvidenceAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, string>> ReadUrlsAsync(
            Guid tenantId, IReadOnlyCollection<Guid> fileIds, CancellationToken cancellationToken)
        {
            ReadCalls++;
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                urls.Where(pair => fileIds.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));
        }
    }

    private sealed class FakeAdjustments(Dictionary<Guid, AdjustmentRef> refs) : IAdjustmentRepository
    {
        public Task<AdjustmentRef?> FindRefAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(tenantId == Tenant ? refs.GetValueOrDefault(id) : null);

        public Task<Adjustment?> GetAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<Adjustment?> FindAsync(Guid tenantId, Guid id, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(Adjustment adjustment) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<AdjustmentStatus, int>> CountByStatusAsync(
            Guid tenantId, Guid? warehouseId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<AdjustmentPage> ListAsync(
            Guid tenantId, AdjustmentStatus? status, Guid? warehouseId, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<string> NextNumberAsync(Guid tenantId, DateOnly today, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> NextNumbersAsync(
            Guid tenantId, DateOnly today, int count, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<OpenCountVariance>> ListOpenCountVariancesAsync(
            Guid tenantId, IReadOnlyCollection<Guid> variantIds, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    // IWarehouseTaskRepository tiene una veintena de miembros y el lector usa uno: el resto lanza, para que una dependencia nueva se note.
    public class TaskRepositoryProxy : DispatchProxy
    {
        public Dictionary<Guid, TaskRef> Refs { get; set; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name != nameof(IWarehouseTaskRepository.FindRefsAsync))
            {
                throw new NotSupportedException(targetMethod.Name);
            }

            var ids = (IReadOnlyCollection<Guid>)args![1]!;
            return Task.FromResult<IReadOnlyDictionary<Guid, TaskRef>>(
                Refs.Where(pair => ids.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value));
        }
    }

    private static IWarehouseTaskRepository TaskRefs(Dictionary<Guid, TaskRef> refs)
    {
        var proxy = DispatchProxy.Create<IWarehouseTaskRepository, TaskRepositoryProxy>();
        ((TaskRepositoryProxy)(object)proxy).Refs = refs;
        return proxy;
    }

    private static Incident NewIncident(IReadOnlyList<IncidentEvidence>? evidence = null, IncidentType type = IncidentType.UnreadableLabel) =>
        Incident.Report(
            Tenant,
            "NOV-20261128-0001",
            WarehouseId.New(),
            OwnerId.New(),
            type,
            IncidentSubject.Empty,
            null,
            null,
            null,
            evidence ?? [],
            Guid.CreateVersion7(),
            "zebra-01",
            "key-1",
            Now,
            Now.AddMinutes(1));

    private static IncidentReferenceReader Reader(
        IWmsEvidenceLookup? evidence = null,
        IAdjustmentRepository? adjustments = null,
        IWarehouseTaskRepository? tasks = null) =>
        new(
            tasks ?? TaskRefs([]),
            adjustments ?? new FakeAdjustments([]),
            evidence ?? new FakeEvidence([]));

    [Fact]
    public async Task APhotoWithAnAvailableFileGetsItsUrlAndAnUnavailableOneGetsNone()
    {
        var ready = Guid.CreateVersion7();
        var uploading = Guid.CreateVersion7();
        var incident = NewIncident(
        [
            IncidentEvidence.Create(ready, IncidentEvidenceKind.Photo, null),
            IncidentEvidence.Create(uploading, IncidentEvidenceKind.Photo, null),
        ]);
        var evidence = new FakeEvidence(new() { [ready] = "https://r2.test/foto" });

        var references = await Reader(evidence).ReadAsync(incident, Ct);

        Assert.Equal("https://r2.test/foto", references.EvidenceUrls[ready]);
        Assert.False(references.EvidenceUrls.ContainsKey(uploading));
        Assert.Equal(1, evidence.ReadCalls);
    }

    [Fact]
    public async Task AnIncidentWithoutPhotosDoesNotAskStorageForUrls()
    {
        var evidence = new FakeEvidence([]);

        var references = await Reader(evidence).ReadAsync(NewIncident(), Ct);

        Assert.Empty(references.EvidenceUrls);
        Assert.Equal(0, evidence.ReadCalls);
    }

    [Fact]
    public async Task TheAdjustmentAndTheCountTravelWithNumberAndStatus()
    {
        var incident = NewIncident(type: IncidentType.CountVariance);
        var adjustmentId = Guid.CreateVersion7();
        var countId = Guid.CreateVersion7();
        incident.AttachAdjustment(adjustmentId);
        incident.LinkVerification(countId, Now);
        var adjustments = new FakeAdjustments(new() { [adjustmentId] = new AdjustmentRef("ADJ-20261128-0001", AdjustmentStatus.Approved) });
        var tasks = TaskRefs(new() { [countId] = new TaskRef("TSK-20261128-0007", WarehouseTaskStatus.InProgress) });

        var references = await Reader(adjustments: adjustments, tasks: tasks).ReadAsync(incident, Ct);

        Assert.Equal(("ADJ-20261128-0001", "Approved"), (references.AdjustmentNumber, references.AdjustmentStatus));
        Assert.Equal(("TSK-20261128-0007", "InProgress"), (references.VerificationTaskNumber, references.VerificationTaskStatus));
    }

    [Fact]
    public async Task AnIdThatIsNotFoundLeavesNumberAndStatusNull()
    {
        var incident = NewIncident(type: IncidentType.CountVariance);
        incident.AttachAdjustment(Guid.CreateVersion7());
        incident.LinkVerification(Guid.CreateVersion7(), Now);

        var references = await Reader().ReadAsync(incident, Ct);

        Assert.Null(references.AdjustmentNumber);
        Assert.Null(references.AdjustmentStatus);
        Assert.Null(references.VerificationTaskNumber);
        Assert.Null(references.VerificationTaskStatus);
    }

    [Fact]
    public async Task AnIncidentWithoutLinksLeavesThemNull()
    {
        var references = await Reader().ReadAsync(NewIncident(), Ct);

        Assert.Null(references.AdjustmentNumber);
        Assert.Null(references.VerificationTaskNumber);
    }
}
