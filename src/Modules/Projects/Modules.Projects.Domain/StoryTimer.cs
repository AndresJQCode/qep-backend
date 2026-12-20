namespace Modules.Projects.Domain;

/// <summary>
/// Cronómetro (<c>Timer</c> del glosario; la clase es <c>StoryTimer</c> porque <c>Timer</c> choca con <c>System.Threading.Timer</c> en cada
/// archivo con <c>ImplicitUsings</c>): la medición en curso del tiempo de una persona en una historia. Una persona tiene uno solo, y lo
/// garantiza un índice único de la base. La fila sólo existe mientras corre: detenerlo la borra y crea el <see cref="TimeEntry"/>. Vive fuera
/// del agregado <see cref="Project"/>, que lo crea (<see cref="Project.StartTimer"/>) sin tocar su versión.
/// </summary>
public sealed class StoryTimer
{
    private StoryTimer()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid StoryId { get; private set; }

    /// <summary>La membresía de quien mide, no el usuario.</summary>
    public Guid MemberId { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    internal static StoryTimer Start(ProjectStory story, Guid memberId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(story);
        return new StoryTimer
        {
            Id = Guid.CreateVersion7(),
            TenantId = story.TenantId,
            ProjectId = story.ProjectId,
            StoryId = story.Id,
            MemberId = memberId,
            StartedAt = now,
        };
    }

    /// <summary>Detiene el cronómetro y devuelve el registro, con los minutos redondeados hacia arriba (mínimo 1) y la fecha local del inicio
    /// (<paramref name="startedOn"/>). Es público porque detener se permite con el proyecto pausado, así que no pasa por <see cref="Project"/>. El
    /// registro no tiene tope de minutos: guarda los reales.</summary>
    public TimeEntry Stop(DateTimeOffset now, DateOnly startedOn) =>
        TimeEntry.FromTimer(this, startedOn, RoundedMinutes(StartedAt, now), now);

    /// <summary>Minutos enteros hacia arriba, con aritmética de ticks (sin <c>double</c>): 0 s → 1, 30 s → 1, 60 s → 1, 61 s → 2. Un fin anterior
    /// al inicio (el reloj de otro pod) también es 1.</summary>
    public static int RoundedMinutes(DateTimeOffset startedAt, DateTimeOffset stoppedAt) =>
        Math.Max(1, (int)Math.Ceiling((decimal)Math.Max(0, (stoppedAt - startedAt).Ticks) / TimeSpan.TicksPerMinute));
}
