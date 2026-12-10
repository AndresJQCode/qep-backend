using Modules.Wms.Application;

namespace Modules.Wms.UnitTests;

/// <summary>Spec 2026-12-07 (reubicación asistida por IA) §6.8: la IA no ejecuta nada. Ni las rutas de IA ni el runner reciben algo con
/// qué crear tareas, mover saldo o guardar recibos, y sólo la explicación lee propuestas.</summary>
public sealed class IntelligenceAiHandlerDependenciesTests
{
    [Fact]
    public void TheAiHandlersCannotTouchTasksTheLedgerOrReceipts()
    {
        Type[] handlers =
        [
            typeof(RecommendRelocationHandler),
            typeof(ExplainRelocationProposalHandler),
            typeof(AskIntelligenceQuestionHandler),
            typeof(ListIntelligenceAiLogHandler),
            typeof(GetIntelligenceAiStatusHandler),
            typeof(IntelligenceAiRunner),
        ];

        foreach (var handler in handlers)
        {
            var dependencies = handler.GetConstructors().Single().GetParameters().Select(parameter => parameter.ParameterType).ToList();

            Assert.DoesNotContain(typeof(IWarehouseTaskRepository), dependencies);
            Assert.DoesNotContain(typeof(IInventoryLedger), dependencies);
            Assert.DoesNotContain(typeof(IOperationReceipts), dependencies);
            if (handler != typeof(ExplainRelocationProposalHandler))
            {
                Assert.DoesNotContain(typeof(IRelocationProposalRepository), dependencies);
            }
        }
    }
}
