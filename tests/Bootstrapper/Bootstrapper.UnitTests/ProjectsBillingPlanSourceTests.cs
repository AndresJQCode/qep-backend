using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Modules.Quotations.Infrastructure.Persistence;
using Npgsql;
using ProjectsTrigger = Modules.Projects.Domain.ProjectMilestoneTrigger;
using QuotationsTrigger = Modules.Quotations.Domain.ProjectMilestoneTrigger;

namespace Bootstrapper.UnitTests;

/// <summary>
/// Tarjeta 681: el adaptador del plan de cobro traduce el disparador de un hito de Quotations al de Projects por nombre. El esperado de cada
/// valor está escrito a mano; un valor nuevo de Quotations deja roja <see cref="EveryQuotationTriggerIsCoveredByTheTable"/> hasta que alguien
/// decida a cuál de Projects va, y un renombre no compila en el <c>switch</c> del adaptador.
/// </summary>
public sealed class ProjectsBillingPlanSourceTests
{
    public static TheoryData<QuotationsTrigger, ProjectsTrigger> Expected => new()
    {
        { QuotationsTrigger.Approval, ProjectsTrigger.Approval },
        { QuotationsTrigger.PhaseDelivery, ProjectsTrigger.PhaseDelivery },
        { QuotationsTrigger.Closing, ProjectsTrigger.Closing },
        { QuotationsTrigger.Date, ProjectsTrigger.Date },
    };

    [Fact]
    public void EveryQuotationTriggerIsCoveredByTheTable() =>
        Assert.Equal(
            [.. Enum.GetValues<QuotationsTrigger>().Order()],
            [.. Expected.Select(row => row.Data.Item1).Order()]);

    [Theory]
    [MemberData(nameof(Expected))]
    public void EveryQuotationTriggerMapsToItsOwn(QuotationsTrigger trigger, ProjectsTrigger expected) =>
        Assert.Equal(expected, ProjectsBillingPlanSource.TriggerOf(trigger));

    // Tarjeta 720: sólo un dato ilegible se omite. Una base caída y una cancelación suben y no se registran como plan ilegible.
    [Fact]
    public async Task ADatabaseFailureIsNotTakenForAnUnreadablePlan()
    {
        var logger = new CapturingLogger();
        await using var context = UnreachableContext();

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => new ProjectsBillingPlanSource(context, logger)
            .FindManyAsync(Guid.CreateVersion7(), [Guid.CreateVersion7()], TestContext.Current.CancellationToken));

        Assert.IsType<NpgsqlException>(thrown.InnerException ?? thrown, exactMatch: false);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public async Task ACancellationIsNotTakenForAnUnreadablePlan()
    {
        var logger = new CapturingLogger();
        await using var context = UnreachableContext();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProjectsBillingPlanSource(context, logger)
            .FindManyAsync(Guid.CreateVersion7(), [Guid.CreateVersion7()], new CancellationToken(canceled: true)));

        Assert.Empty(logger.Messages);
    }

    // Un puerto en el que nadie escucha: la consulta falla al abrir la conexión, sin contenedor.
    private static QuotationsDbContext UnreachableContext() =>
        new(new DbContextOptionsBuilder<QuotationsDbContext>().UseNpgsql("Host=127.0.0.1;Port=1;Database=none;Username=none;Timeout=2").Options);

    private sealed class CapturingLogger : ILogger<ProjectsBillingPlanSource>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }

    [Fact]
    public void AnUnknownTriggerFailsLoudly() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ProjectsBillingPlanSource.TriggerOf((QuotationsTrigger)99));
}
