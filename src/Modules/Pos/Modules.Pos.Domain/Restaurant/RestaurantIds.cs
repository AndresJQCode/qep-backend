namespace Modules.Pos.Domain.Restaurant;

/// <summary>El id de una cuenta de mesa. Lo pone el cliente: repetirlo no abre otra cuenta (spec 905).</summary>
public readonly record struct TableCheckId(Guid Value);
