using BuildingBlocks.Application;

namespace Modules.Hr.Application;

/// <summary>El candado del árbol de cargos de un tenant: quién puede cambiar a quién reporta un cargo, de a uno.</summary>
public static class PositionTreeLock
{
    public const int Namespace = AdvisoryLockNamespaces.HrPositionTree;
}
