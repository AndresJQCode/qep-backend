namespace Modules.Payroll.Application;

/// <summary>
/// El cuerpo del <c>POST</c> de una solicitud. No lleva empleado: la ficha sale de la membresía de quien llama.
/// <see cref="CompanyId"/> sólo es obligatorio con contrato en dos compañías. Todo es nullable para que el validador responda 422
/// por campo.
/// </summary>
public sealed record LeaveRequestCreateRequest(string? Type, Guid? CompanyId, DateOnly? StartDate, DateOnly? EndDate, string? Notes);

/// <summary>El mismo cuerpo que el alta, sin <c>notes</c>: el preview no las lee.</summary>
public sealed record LeaveRequestPreviewRequest(string? Type, Guid? CompanyId, DateOnly? StartDate, DateOnly? EndDate);
