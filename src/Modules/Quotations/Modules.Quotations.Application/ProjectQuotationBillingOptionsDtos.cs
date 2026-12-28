namespace Modules.Quotations.Application;

/// <summary>
/// Las empresas y cuentas que se pueden elegir en «Precio y pagos» de una cotización de proyecto. Notas BFF:
/// <list type="bullet">
/// <item>No se usa <c>GET /companies</c> porque exige <c>companies.company.read</c>: quien gestiona proyectos sin ese permiso
/// tiene que poder llenar el selector, así que esta lectura pide sólo <c>projects.manage</c> y no lleva más datos de la empresa
/// que los que el selector pinta.</item>
/// <item>Toda empresa de la lista admite además «sin cuenta» (<c>billingAccount</c> con banco, número y moneda nulos), tenga o no
/// cuentas. No viaja como una fila porque la pantalla ya la pinta siempre.</item>
/// </list>
/// </summary>
public sealed record ProjectQuotationBillingOptionsDto(IReadOnlyList<ProjectQuotationBillingCompanyOption> Companies);

/// <summary>Una empresa activa: <paramref name="Id"/> es el <c>companyId</c> de <c>billingAccount</c>.</summary>
public sealed record ProjectQuotationBillingCompanyOption(
    Guid Id, string Name, IReadOnlyList<ProjectQuotationBillingAccountOption> Accounts);

/// <summary>Una cuenta tal como la tiene la empresa: los tres valores se copian a <c>billingAccount</c>.</summary>
public sealed record ProjectQuotationBillingAccountOption(string BankName, string AccountNumber, string Currency);
