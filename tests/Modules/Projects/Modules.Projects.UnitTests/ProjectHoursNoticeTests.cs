using Modules.Projects.Domain;

namespace Modules.Projects.UnitTests;

/// <summary>Cuándo vuelve a avisar el consumo de horas (tarjeta 790): sólo al cruzar un umbral hacia arriba.</summary>
public sealed class ProjectHoursNoticeTests
{
    private static readonly Guid Tenant = Guid.Parse("01900000-0000-7000-8000-0000000000f1");
    private static readonly Guid ProjectId = Guid.Parse("01900000-0000-7000-8000-0000000000f2");
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    private static ProjectHoursNotice At(HoursStatus level)
    {
        var notice = ProjectHoursNotice.Start(Tenant, ProjectId, Now);
        notice.Observe(level, Now);
        return notice;
    }

    [Fact]
    public void ANewNoticeIsOnTrackAndHasSentNothing()
    {
        var notice = ProjectHoursNotice.Start(Tenant, ProjectId, Now);

        Assert.Equal((Tenant, ProjectId, HoursStatus.OnTrack, 0, Now),
            (notice.TenantId, notice.ProjectId, notice.Level, notice.Sent, notice.UpdatedAt));
    }

    [Theory]
    [InlineData(HoursStatus.OnTrack, HoursStatus.AtRisk, true, 1)]
    [InlineData(HoursStatus.AtRisk, HoursStatus.Over, true, 2)]
    [InlineData(HoursStatus.OnTrack, HoursStatus.Over, true, 1)]
    [InlineData(HoursStatus.Over, HoursStatus.AtRisk, false, 1)]
    [InlineData(HoursStatus.AtRisk, HoursStatus.OnTrack, false, 1)]
    [InlineData(HoursStatus.Over, HoursStatus.OnTrack, false, 1)]
    [InlineData(HoursStatus.OnTrack, HoursStatus.OnTrack, false, 0)]
    [InlineData(HoursStatus.AtRisk, HoursStatus.AtRisk, false, 1)]
    [InlineData(HoursStatus.Over, HoursStatus.Over, false, 1)]
    public void ItCrossesOnlyUpwards(HoursStatus from, HoursStatus to, bool crosses, int sent)
    {
        var notice = At(from);

        var crossed = notice.Observe(to, Now.AddHours(1));

        Assert.Equal((crosses, to, sent), (crossed, notice.Level, notice.Sent));
        // Sin cambio de nivel no se toca la fila: nada que escribir.
        Assert.Equal(from == to ? Now : Now.AddHours(1), notice.UpdatedAt);
    }

    [Fact]
    public void GoingDownAndCrossingAgainNotifiesAgain()
    {
        var notice = ProjectHoursNotice.Start(Tenant, ProjectId, Now);

        var crossings = new[] { HoursStatus.AtRisk, HoursStatus.Over, HoursStatus.AtRisk, HoursStatus.Over }
            .Select(level => notice.Observe(level, Now))
            .ToArray();

        Assert.Equal([true, true, false, true], crossings);
        Assert.Equal(3, notice.Sent);
    }
}
