namespace Modules.Wms.Domain.Inbound;

/// <summary>De qué documento de origen viene un documento de entrada. Se persiste por nombre; no se renombra.</summary>
public static class InboundSourceTypes
{
    public const string PurchaseOrder = "PurchaseOrder";
}

/// <summary>Se persiste por nombre; no se renombra.</summary>
public enum InboundDocumentStatus
{
    Open,
    Closed,
}

/// <summary>Se persiste por nombre; no se renombra.</summary>
public enum ReceiptStatus
{
    Counting,
    Confirmed,
    Discarded,
}

/// <summary>Estado físico de lo contado. Se persiste por nombre; no se renombra.</summary>
public enum ReceiptCondition
{
    Good,
    Damaged,
}
