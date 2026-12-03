namespace Modules.Wms.Domain.Tasks;

/// <summary>Qué hace una tarea de bodega. Se persiste por nombre; no se renombra. Los demás tipos del spec 2026-11-26 §6.2 entran con
/// su corte.</summary>
public enum WarehouseTaskType
{
    Move,

    /// <summary>Conteo ciego de verificación de una ubicación (spec 2026-11-26 §6.2, DA-39).</summary>
    Count,

    /// <summary>Llevar lo recibido del muelle a una ubicación de almacenamiento, donde recién queda disponible (spec T4 §5.1).</summary>
    Putaway,

    /// <summary>Llevar de reserva a picking lo que un pedido de salida necesita y picking no tiene (spec T5 §5.5, D-6): un solo paso, la
    /// asignación viaja con la mercancía.</summary>
    Replenish,

    /// <summary>Recoger un pedido de salida en dos pasos (spec T6 §5.3): tomar del bin a <c>HANDLING</c> y entregar en una estación de
    /// empaque. La asignación viaja con la mercancía en los dos pasos.</summary>
    Pick,

    /// <summary>Verificar y empacar en placas lo que un pedido de salida tiene en la estación (spec T7 §5.4): un paso, sin <c>HANDLING</c>; la
    /// asignación entra a la placa. No cierra al empacar la última unidad: cierra con <c>finish</c>.</summary>
    Pack,

    /// <summary>Llevar las placas de un pedido empacado de la estación a un carril de despacho (spec T7 §5.7): una línea por placa, sin variante;
    /// el carril se escoge al confirmar. La placa se mueve entera, con sus reservas.</summary>
    Stage,

    /// <summary>Corregir un producto equivocado que llegó del picking (spec T7 §5.10, D-19): devolver lo equivocado (al bin del pick o a cuarentena)
    /// y traer lo correcto a la estación, un paso por línea, cada una con su destino. La línea «traer» lleva la asignación con la mercancía.</summary>
    Exchange,

    /// <summary>Llevar lo que una recepción apartó para un pedido de salida corto del muelle a una estación de empaque (spec T8 §5.4), un paso por
    /// línea, sin destino planeado (se escoge al confirmar entre estaciones). Cada línea lleva la asignación con la mercancía.</summary>
    CrossDock,
}
