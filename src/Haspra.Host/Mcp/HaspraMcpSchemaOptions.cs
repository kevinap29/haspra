using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace Haspra.Host.Mcp;

/// <summary>
/// Translates .NET DataAnnotations (<see cref="RangeAttribute"/>, <see cref="MinLengthAttribute"/>,
/// <see cref="MaxLengthAttribute"/>, <see cref="AllowedValuesAttribute"/>) on MCP tool parameters
/// and argument DTOs into formal JSON Schema 2020-12 keywords (<c>minimum</c>, <c>maximum</c>,
/// <c>minLength</c>, <c>maxLength</c>, <c>minItems</c>, <c>maxItems</c>, <c>enum</c>) while keeping
/// plain wire types so invalid inputs flow cleanly into Gate 1 FluentValidation and return structured
/// <c>IsError=true</c> responses.
/// </summary>
public static class HaspraMcpSchemaOptions
{
    public static AIJsonSchemaCreateOptions Create() => new()
    {
        TransformSchemaNode = TransformNode
    };

    private static JsonNode TransformNode(AIJsonSchemaCreateContext context, JsonNode schema)
    {
        if (schema is not JsonObject obj)
        {
            return schema;
        }

        if (context.GetCustomAttribute<RangeAttribute>() is { } range)
        {
            SetNumericKeyword(obj, "minimum", range.Minimum);
            SetNumericKeyword(obj, "maximum", range.Maximum);
        }

        if (context.GetCustomAttribute<MinLengthAttribute>() is { } minLen)
        {
            if (HasSchemaType(obj, "array"))
            {
                obj["minItems"] = minLen.Length;
            }
            else if (HasSchemaType(obj, "string"))
            {
                obj["minLength"] = minLen.Length;
            }
        }

        if (context.GetCustomAttribute<MaxLengthAttribute>() is { } maxLen)
        {
            if (HasSchemaType(obj, "array"))
            {
                obj["maxItems"] = maxLen.Length;
            }
            else if (HasSchemaType(obj, "string"))
            {
                obj["maxLength"] = maxLen.Length;
            }
        }

        if (context.GetCustomAttribute<AllowedValuesAttribute>() is { Values.Length: > 0 } allowed)
        {
            var enumArray = new JsonArray();
            foreach (var val in allowed.Values)
            {
                enumArray.Add(CreatePrimitiveJsonValue(val));
            }

            obj["enum"] = enumArray;
        }

        return obj;
    }

    private static JsonNode? CreatePrimitiveJsonValue(object? value) =>
        value switch
        {
            null => null,
            string s => JsonValue.Create(s),
            bool b => JsonValue.Create(b),
            int i => JsonValue.Create(i),
            long l => JsonValue.Create(l),
            float f => JsonValue.Create(f),
            double d => JsonValue.Create(d),
            decimal m => JsonValue.Create(m),
            _ => JsonValue.Create(Convert.ToString(value, CultureInfo.InvariantCulture))
        };

    private static void SetNumericKeyword(JsonObject obj, string keyword, object value)
    {
        switch (value)
        {
            case int i:
                obj[keyword] = i;
                break;
            case long l:
                obj[keyword] = l;
                break;
            case float f:
                obj[keyword] = f;
                break;
            case double d:
                obj[keyword] = d;
                break;
            case decimal m:
                obj[keyword] = m;
                break;
            default:
                if (double.TryParse(
                    Convert.ToString(value, CultureInfo.InvariantCulture),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var parsed))
                {
                    obj[keyword] = parsed;
                }

                break;
        }
    }

    private static bool HasSchemaType(JsonObject obj, string targetType)
    {
        if (!obj.TryGetPropertyValue("type", out var typeNode) || typeNode is null)
        {
            return false;
        }

        if (typeNode is JsonValue single && single.TryGetValue<string>(out var singleStr))
        {
            return string.Equals(singleStr, targetType, StringComparison.Ordinal);
        }

        if (typeNode is JsonArray array)
        {
            foreach (var item in array)
            {
                if (item is JsonValue itemVal &&
                    itemVal.TryGetValue<string>(out var itemStr) &&
                    string.Equals(itemStr, targetType, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Shared DRY registration helper for <see cref="HaspraMcpTools"/> across both
/// Streamable HTTP (<c>/mcp</c>) and local <c>--stdio</c> transports so JSON Schema 2020-12
/// input constraints and MCP <c>outputSchema</c> / <c>StructuredContent</c> are identical everywhere.
/// </summary>
public static class HaspraMcpBuilderExtensions
{
    public static IMcpServerBuilder AddHaspraMcpTools(this IMcpServerBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var schemaOptions = HaspraMcpSchemaOptions.Create();
        var methods = typeof(HaspraMcpTools)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
            .ToArray();

        foreach (var method in methods)
        {
            var attr = method.GetCustomAttribute<McpServerToolAttribute>()!;
            var outputSchema = attr.UseStructuredContent && attr.OutputSchemaType is not null
                ? AIJsonUtilities.CreateJsonSchema(
                    attr.OutputSchemaType,
                    serializerOptions: HaspraMcpTools.CreateMutableJsonOptions(),
                    inferenceOptions: schemaOptions)
                : (System.Text.Json.JsonElement?)null;

            builder.Services.AddSingleton<McpServerTool>(sp =>
                McpServerTool.Create(
                    method,
                    requestContext =>
                        (requestContext.Services ?? sp).GetRequiredService<HaspraMcpTools>(),
                    new McpServerToolCreateOptions
                    {
                        Services = sp,
                        Name = attr.Name,
                        Title = attr.Title,
                        ReadOnly = attr.ReadOnly,
                        Destructive = attr.Destructive,
                        Idempotent = attr.Idempotent,
                        OpenWorld = attr.OpenWorld,
                        UseStructuredContent = attr.UseStructuredContent,
                        OutputSchema = outputSchema,
                        SerializerOptions = HaspraMcpTools.CreateMutableJsonOptions(),
                        SchemaCreateOptions = schemaOptions
                    }));
        }

        return builder;
    }
}
