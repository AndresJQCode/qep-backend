namespace BuildingBlocks.Application;

/// <summary>
/// Qué valor lleva, cuando no es <c>null</c>, un campo de un cuerpo declarado como <c>JsonElement</c> para distinguir ausente de
/// <c>null</c>. Sólo describe el contrato en el OpenAPI (lo publica el transformador de esquemas de Api): quien lee el campo sigue
/// validando el JSON que llega.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class JsonFieldTypeAttribute(Type valueType) : Attribute
{
    public Type ValueType { get; } = valueType;

    /// <summary>La ausencia del campo es un error, así que el OpenAPI lo publica obligatorio (puede seguir aceptando <c>null</c>).</summary>
    public bool Required { get; init; }
}
