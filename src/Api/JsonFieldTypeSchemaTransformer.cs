using BuildingBlocks.Application;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Api;

/// <summary>
/// Publica el tipo de los campos marcados con <see cref="JsonFieldTypeAttribute"/>: sin esto salen como una referencia al componente
/// <c>JsonElement</c>, que no dice nada. Trabaja sobre el esquema del objeto que los contiene, sea el cuerpo o uno anidado, y reemplaza
/// la propiedad entera, porque editar la referencia cambiaría el componente que comparten todos los demás <c>JsonElement</c>.
/// </summary>
internal sealed class JsonFieldTypeSchemaTransformer : IOpenApiSchemaTransformer
{
    public async Task TransformAsync(
        OpenApiSchema schema, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (schema.Properties is null)
        {
            return;
        }

        foreach (var property in context.JsonTypeInfo.Properties)
        {
            if (property.AttributeProvider?.GetCustomAttributes(typeof(JsonFieldTypeAttribute), inherit: false)
                    is not [JsonFieldTypeAttribute declared]
                || !schema.Properties.ContainsKey(property.Name))
            {
                continue;
            }

            schema.Properties[property.Name] = await NullableSchemaAsync(declared.ValueType, context, cancellationToken);
            if (declared.Required)
            {
                (schema.Required ??= new HashSet<string>()).Add(property.Name);
            }
        }
    }

    private static async Task<OpenApiSchema> NullableSchemaAsync(
        Type valueType, OpenApiSchemaTransformerContext context, CancellationToken cancellationToken)
    {
        if (!valueType.IsValueType)
        {
            // Nullable<> no admite un tipo de referencia: se agrega null a una copia, para no tocar un esquema que otro use.
            var copy = (OpenApiSchema)(await context.GetOrCreateSchemaAsync(valueType, cancellationToken: cancellationToken))
                .CreateShallowCopy();
            copy.Type |= JsonSchemaType.Null;
            return copy;
        }

        var value = await context.GetOrCreateSchemaAsync(
            typeof(Nullable<>).MakeGenericType(Nullable.GetUnderlyingType(valueType) ?? valueType),
            cancellationToken: cancellationToken);

        // Las opciones web leen números desde texto y el esquema lo anuncia; estos campos se leen a mano y no lo aceptan.
        if (value.Type is { } type && (type & (JsonSchemaType.Integer | JsonSchemaType.Number)) != 0)
        {
            value.Type = type & ~JsonSchemaType.String;
            value.Pattern = null;
        }

        return value;
    }
}
