using Microsoft.OpenApi;
using ONNX_Runner.Models.Requests;
using System.Text.Json.Nodes;

namespace ONNX_Runner.Endpoints;

/// <summary>Describes the preferred HTTP request shapes independently of their tolerant JSON readers.</summary>
public static class OpenApiConfiguration
{
    public static void AddServices(IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddOpenApi(options => options.AddSchemaTransformer((schema, context, _) =>
        {
            if (context.JsonPropertyInfo?.CustomConverter is OptionalLanguageJsonConverter)
                schema.Type = JsonSchemaType.String | JsonSchemaType.Null;

            Type requestType = context.JsonTypeInfo.Type;
            if (requestType == typeof(OpenAiSpeechRequest) || requestType == typeof(TsubakiSpeechRequest))
                schema.Properties!["voice"] = CreateVoiceSchema();

            return Task.CompletedTask;
        }));
    }

    private static OpenApiSchema CreateVoiceSchema() => new()
    {
        Default = JsonValue.Create("piper_base"),
        OneOf =
        [
            new OpenApiSchema { Type = JsonSchemaType.String },
            new OpenApiSchema
            {
                Type = JsonSchemaType.Object,
                Required = new HashSet<string> { "id" },
                Properties = new Dictionary<string, IOpenApiSchema>
                {
                    ["id"] = new OpenApiSchema { Type = JsonSchemaType.String }
                }
            },
            new OpenApiSchema { Type = JsonSchemaType.Null }
        ]
    };
}
