namespace Modules.Projects.Domain;

/// <summary>De dónde salió un registro de tiempo: del cronómetro al detenerlo o escrito a mano. Viaja por nombre.</summary>
public enum TimeEntrySource
{
    Timer,
    Manual,
}

/// <summary>Qué campo de un registro de tiempo cambió al editarlo. El orden de los valores es el del contrato —fecha, minutos y nota— y
/// <c>Project.EditTimeEntry</c> devuelve la lista ordenada por él. Cómo se llama cada campo en el contrato HTTP lo decide Application.</summary>
public enum TimeEntryField
{
    Date,
    Minutes,
    Note,
}

/// <summary>Lo que se escribe de un registro de tiempo: la fecha local del tenant, los minutos y la nota tal como llegan. Lo reciben
/// <c>Project.LogTime</c>, <c>Project.EditTimeEntry</c>, <c>TimeEntry.Manual</c> y <c>TimeEntry.Edit</c>. No valida ni normaliza: eso lo hace
/// <see cref="TimeEntry"/>. <c>today</c> y <c>now</c> no entran: son el reloj de la operación, no lo que se escribe.</summary>
public sealed record TimeEntryValues(DateOnly Date, int Minutes, string? Note);

/// <summary>
/// Registro de tiempo (<c>TimeEntry</c>): los minutos que una persona trabajó en una historia en una fecha. Vive fuera del agregado
/// <see cref="Project"/> (su propia tabla y su propio repositorio, como <see cref="ProjectStoryActivity"/>), pero sólo lo crean y lo cambian
/// los métodos de <see cref="Project"/> que llaman <see cref="Project.EnsureWritable()"/>, y el cronómetro al detenerse
/// (<see cref="StoryTimer.Stop"/>). Registrar tiempo no sube la versión del proyecto: si lo hiciera, cada registro invalidaría el
/// <c>If-Match</c> del tablero que tienen abierto los demás.
/// </summary>
public sealed class TimeEntry
{
    /// <summary>El tope de lo que una persona escribe (entrada a mano y minutos nuevos de una edición). Un registro del cronómetro no lo tiene:
    /// guarda los minutos reales, y al editarlo esos minutos pasan mientras nadie los cambie (<see cref="Edit"/>).</summary>
    public const int MaxManualMinutes = 1440;

    /// <summary>El mensaje del 422 de minutos fuera de 1 a <see cref="MaxManualMinutes"/>; lo comparten el validador de Application y el dominio.</summary>
    public static readonly string MinutesRangeMessage = $"Registra entre 1 y {MaxManualMinutes} minutos.";

    public const int NoteMaxLength = 500;

    private TimeEntry()
    {
    }

    public Guid Id { get; private set; }

    public Guid TenantId { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid StoryId { get; private set; }

    /// <summary>La membresía del autor (como <c>ActorMemberId</c>), no el usuario.</summary>
    public Guid MemberId { get; private set; }

    /// <summary>La fecha local del tenant: la de inicio si salió del cronómetro.</summary>
    public DateOnly Date { get; private set; }

    public int Minutes { get; private set; }

    /// <summary>Recortada; vacía queda <c>null</c>.</summary>
    public string? Note { get; private set; }

    public TimeEntrySource Source { get; private set; }

    /// <summary>Si las horas se le cobran al cliente (tarjeta 647). Nace en <c>true</c>; apartarlas (<see cref="Project.SetTimeEntryBillable"/>) es
    /// un cambio del registro, no un estado aparte. El estado de cobro que ve la pantalla se deriva con <see cref="TimeEntryBilling.StateOf"/>.</summary>
    public bool Billable { get; private set; }

    /// <summary>El cobro que reclama este registro (tarjeta 647), o <c>null</c>. A lo sumo uno, y sólo si es facturable: la base lo exige
    /// (<c>CK_project_time_entries_claim</c>). Lo escribe el borrador de cobro (<see cref="Claim"/>) y lo suelta apartar el registro.</summary>
    public Guid? ChargeId { get; private set; }

    /// <summary>Token de concurrencia: nace en 1 y sube una vez por edición con cambios.</summary>
    public long Version { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    internal static TimeEntry Manual(
        ProjectStory story, Guid memberId, TimeEntryValues values, DateOnly today, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(story);
        ArgumentNullException.ThrowIfNull(values);
        EnsureNotFuture(values.Date, today);
        return new TimeEntry
        {
            Id = Guid.CreateVersion7(),
            TenantId = story.TenantId,
            ProjectId = story.ProjectId,
            StoryId = story.Id,
            MemberId = memberId,
            Date = values.Date,
            Minutes = RequireMinutes(values.Minutes),
            Note = NormalizeNote(values.Note),
            Source = TimeEntrySource.Manual,
            Billable = true,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>El registro de un cronómetro detenido: <c>Timer</c>, sin nota, en la fecha local del inicio y con los minutos que llegan (≥ 1,
    /// sin tope: el aviso del cronómetro largo es de otra rebanada y recortar inventaría un dato).</summary>
    internal static TimeEntry FromTimer(StoryTimer timer, DateOnly startedOn, int minutes, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(timer);
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1);
        return new TimeEntry
        {
            Id = Guid.CreateVersion7(),
            TenantId = timer.TenantId,
            ProjectId = timer.ProjectId,
            StoryId = timer.StoryId,
            MemberId = timer.MemberId,
            Date = startedOn,
            Minutes = minutes,
            Note = null,
            Source = TimeEntrySource.Timer,
            Billable = true,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Aplica fecha, minutos y nota. Devuelve los campos que cambiaron, en el orden de <see cref="TimeEntryField"/>; sin cambios no
    /// toca nada. <see cref="Source"/> no cambia: un registro del cronómetro editado sigue siendo <c>Timer</c>. Falla antes de tocar nada.
    /// Los minutos que llegan <b>iguales</b> a los guardados se aceptan sin mirar el tope (así se corrige la nota de un registro del cronómetro
    /// de más de 1440 minutos sin inventar minutos); si <b>cambian</b>, quedan entre 1 y <see cref="MaxManualMinutes"/>, o es 422
    /// <c>validation.failed</c> en <c>minutes</c>. La regla no mira <see cref="Source"/>: un registro a mano nunca guarda más del tope.</summary>
    internal List<TimeEntryField> Edit(TimeEntryValues values, DateOnly today, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(values);
        EnsureNotFuture(values.Date, today);
        var newMinutes = values.Minutes == Minutes ? Minutes : RequireMinutes(values.Minutes);
        var newNote = NormalizeNote(values.Note);
        var changed = new List<TimeEntryField>();
        if (Date != values.Date)
        {
            changed.Add(TimeEntryField.Date);
        }

        if (Minutes != newMinutes)
        {
            changed.Add(TimeEntryField.Minutes);
        }

        if (Note != newNote)
        {
            changed.Add(TimeEntryField.Note);
        }

        if (changed.Count == 0)
        {
            return changed;
        }

        Date = values.Date;
        Minutes = newMinutes;
        Note = newNote;
        Version++;
        UpdatedAt = now;
        return changed;
    }

    /// <summary>Aparta el registro del cobro (<c>false</c>) o lo vuelve a poner (<c>true</c>). Devuelve si cambió algo; lo mismo que ya tiene no toca
    /// nada. Apartarlo suelta el cobro que lo reclamaba (<see cref="ChargeId"/> a <c>null</c>): la base no admite un no facturable con cobro. Que el
    /// cobro ya no se pueda soltar (cobrado) lo decide <see cref="Project.SetTimeEntryBillable"/> antes de llegar acá.</summary>
    internal bool SetBillable(bool billable, DateTimeOffset now)
    {
        if (Billable == billable)
        {
            return false;
        }

        Billable = billable;
        if (!billable)
        {
            ChargeId = null;
        }

        Version++;
        UpdatedAt = now;
        return true;
    }

    /// <summary>Deja el registro reclamado por <paramref name="chargeId"/> y sube su <see cref="Version"/> (tarjeta 650): así un <c>PUT</c>,
    /// <c>DELETE</c> o <c>PUT …/billable</c> en vuelo y el reclamo no ganan los dos. Si se puede reclamar lo decide <see cref="Project.ClaimTimeEntry"/>.</summary>
    internal void Claim(Guid chargeId, DateTimeOffset now)
    {
        ChargeId = chargeId;
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Sube la <see cref="Version"/> sin soltar el cobro (tarjeta 651). Si se puede lo decide <see cref="Project.HoldTimeEntry"/>.</summary>
    internal void Hold(DateTimeOffset now)
    {
        Version++;
        UpdatedAt = now;
    }

    /// <summary>Suelta el cobro que lo reclamaba y sube la <see cref="Version"/> (tarjeta 651). Si se puede lo decide
    /// <see cref="Project.ReleaseTimeEntry"/>.</summary>
    internal void Release(DateTimeOffset now)
    {
        ChargeId = null;
        Version++;
        UpdatedAt = now;
    }

    private static void EnsureNotFuture(DateOnly date, DateOnly today)
    {
        if (date > today)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.TimeEntryFutureDate,
                "The date is after today in the tenant time zone.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["Date"] = ["La fecha no puede ser posterior a hoy."] });
        }
    }

    /// <summary>Los minutos que una persona escribe: de 1 a <see cref="MaxManualMinutes"/>, o 422 <c>validation.failed</c> en <c>minutes</c>. En
    /// <c>POST</c> el validador de Application responde antes con el mismo mensaje.</summary>
    private static int RequireMinutes(int minutes)
    {
        if (minutes is < 1 or > MaxManualMinutes)
        {
            throw new ProjectsDomainException(
                ProjectsErrorCodes.ValidationFailed,
                $"A time entry written by a person has 1 to {MaxManualMinutes} minutes.",
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["Minutes"] = [MinutesRangeMessage] });
        }

        return minutes;
    }

    private static string? NormalizeNote(string? note)
    {
        var trimmed = note?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        if (trimmed.Length > NoteMaxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(note), $"A time entry note has up to {NoteMaxLength} characters.");
        }

        return trimmed;
    }
}
