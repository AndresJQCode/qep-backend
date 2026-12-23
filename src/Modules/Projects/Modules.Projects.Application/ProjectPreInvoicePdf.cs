namespace Modules.Projects.Application;

/// <summary>El PDF de una prefactura y el nombre con que se baja.</summary>
public sealed record ProjectPreInvoicePdfFile(byte[] Content, string FileName);
