namespace Modules.Quotations.Domain;

/// <summary>Los dos avisos al líder sobre una cotización de proyecto enviada (spec 796). Cada uno sale una vez por envío.</summary>
public enum ProjectFollowUpNotice
{
    /// <summary>Pasaron los días hábiles del plazo sin aprobación ni respuesta.</summary>
    AwaitingReply,

    /// <summary>La vigencia está por terminar y sigue sin aprobar.</summary>
    Expiring
}

/// <summary>Los plazos del seguimiento (spec 796, R2). Son fijos: elegirlos queda fuera de la rebanada.</summary>
public static class ProjectQuotationFollowUp
{
    /// <summary>Días hábiles de la empresa después del envío para avisar que el cliente no ha respondido.</summary>
    public const int AwaitingReplyBusinessDays = 5;

    /// <summary>Días de calendario antes de la vigencia para avisar que está por vencer.</summary>
    public const int ExpiringDays = 3;

    /// <summary>
    /// El día desde el que sale el aviso de vencimiento: <see cref="ExpiringDays"/> antes de la vigencia, pero nunca el mismo día
    /// del envío. Con una vigencia a menos de tres días, sale al día siguiente; si eso ya la pasa, quien llama no avisa.
    /// </summary>
    public static DateOnly ExpiringDueOn(DateOnly sentOn, DateOnly validUntil)
    {
        var before = validUntil.AddDays(-ExpiringDays);
        var next = sentOn.AddDays(1);
        return before > next ? before : next;
    }
}
