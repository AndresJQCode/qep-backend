namespace Modules.Hr.Application;

/// <summary>
/// Lo que Hr dice en la precondición de sus escrituras. El <c>If-Match</c> llega crudo al caso de uso y se lee con
/// <c>IfMatchPrecondition</c> (BuildingBlocks) <b>después</b> de autorizar: quien opera en otro tenant recibe 403 y no un 428 sobre
/// un encabezado que todavía no puede usar. La versión vieja es 412 en el caso de uso.
/// </summary>
internal static class HrPreconditions
{
    public const string IfMatchRequired = "A valid If-Match header containing the loaded record version is required.";
}
