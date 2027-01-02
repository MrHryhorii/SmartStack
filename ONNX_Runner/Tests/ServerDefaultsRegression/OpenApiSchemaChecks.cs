using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Services;
using ONNX_Runner.Services.Infrastructure;
using static TestRun;

internal static class OpenApiSchemaChecks
{
    internal static async Task Run(TestRun run)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        OpenApiConfiguration.AddServices(builder.Services);
        builder.Services.AddSingleton<SpeechSynthesisService>(_ =>
            throw new InvalidOperationException("Schema generation must not initialize synthesis."));
        builder.Services.AddSingleton<ResponseFormatDefaults>(_ =>
            throw new InvalidOperationException("Schema generation must not initialize audio defaults."));
        builder.Services.AddSingleton(new ClonerSettings());
        builder.Services.AddSingleton<NativeAudioDependencies>(_ =>
            throw new InvalidOperationException("Schema generation must not initialize native audio."));
        await using var app = builder.Build();

        // Generate the real OpenAPI document without opening sockets or loading models.
        var pipeline = new ApplicationBuilder(app.Services);
        pipeline.UseRouting();
        IEndpointRouteBuilder? routeBuilder = null;
        pipeline.UseEndpoints(routes =>
        {
            SpeechEndpoint.MapRoutes(routes);
            InfoEndpoints.MapCompatibilityRoutes(routes);
            InfoEndpoints.MapExtendedCatalogRoutes(routes);
            routes.MapOpenApi();
            routeBuilder = routes;
        });
        RequestDelegate dispatch = pipeline.Build();

        JsonDocument? document = null;
        await run.CheckAsync("OpenAPI is generated for both production speech routes", async () =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            await using var body = new MemoryStream();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Method = HttpMethods.Get;
            context.Request.Scheme = "http";
            context.Request.Host = new HostString("localhost");
            context.Request.Path = "/openapi/v1.json";
            context.Response.Body = body;
            await dispatch(context);
            Require(context.Response.StatusCode == 200 && context.Response.ContentType?.StartsWith("application/json") == true,
                "The OpenAPI document was not returned as JSON.");
            body.Position = 0;
            document = await JsonDocument.ParseAsync(body);
        });
        if (document == null) return;
        using var response = document;
        JsonElement root = response.RootElement;
        var routes = new (string Path, string Name, string[] Fields)[]
        {
            ("/v1/audio/speech", "GetSpeech",
                ["model", "input", "voice", "response_format", "instructions", "speed", "stream_format", "stream"]),
            ("/tsbk/audio/speech", "GetSpeechExtended",
                ["model", "input", "voice", "response_format", "samplerate", "stream_format", "instructions",
                 "speed", "stream", "early_split", "noise_scale", "noise_w", "equalizer", "effect",
                 "effect_intensity", "environment", "environment_intensity", "pitch", "volume", "language",
                 "clone_intensity", "tone_temperature", "low_pass_q_factor", "extend_reverb_tail"])
        };
        RouteEndpoint[] endpoints = routeBuilder!.DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();

        JsonElement RequestSchema(string path)
        {
            JsonElement schema = root.GetProperty("paths").GetProperty(path).GetProperty("post")
                .GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema");
            if (!schema.TryGetProperty("$ref", out JsonElement reference)) return schema;

            string? name = reference.GetString();
            const string prefix = "#/components/schemas/";
            Require(name?.StartsWith(prefix, StringComparison.Ordinal) == true, "Unexpected request schema reference.");
            return root.GetProperty("components").GetProperty("schemas").GetProperty(name![prefix.Length..]);
        }

        foreach (var (path, name, fields) in routes)
        {
            run.Check("Speech route registration remains unchanged: " + path, () =>
            {
                RouteEndpoint endpoint = endpoints.Single(route => route.RoutePattern.RawText == path);
                Require(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.SequenceEqual(["POST"]) == true &&
                    endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == name &&
                    endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "ip_limit",
                    "The speech endpoint name, HTTP method or rate limit policy changed.");
            });
            run.Check("OpenAPI request fields remain endpoint-specific: " + path, () =>
            {
                JsonElement schema = RequestSchema(path);
                Require(schema.GetProperty("required").EnumerateArray().Select(value => value.GetString())
                    .SequenceEqual(["input"]), "The input requirement changed.");
                string[] actual = schema.GetProperty("properties").EnumerateObject().Select(property => property.Name).ToArray();
                Require(actual.Order().SequenceEqual(fields.Order()), "The advertised standard or extended controls changed.");
            });
            run.Check("OpenAPI voice accepts both supported shapes and the base default: " + path, () =>
            {
                JsonElement voice = RequestSchema(path).GetProperty("properties").GetProperty("voice");
                Require(voice.GetProperty("default").GetString() == "piper_base", "The advertised default voice is wrong.");
                using var expected = JsonDocument.Parse("""
                    [
                        {"type":"string"},
                        {"type":"object","required":["id"],"properties":{"id":{"type":"string"}}},
                        {"type":"null"}
                    ]
                    """);
                Require(!voice.TryGetProperty("type", out _) &&
                    !voice.TryGetProperty("$ref", out _) &&
                    JsonElement.DeepEquals(voice.GetProperty("oneOf"), expected.RootElement),
                    "The voice schema does not describe the supported string, object and null forms.");
            });
        }
        run.Check("Both speech routes advertise an identical voice contract", () =>
        {
            JsonElement standard = RequestSchema(routes[0].Path).GetProperty("properties").GetProperty("voice");
            JsonElement extended = RequestSchema(routes[1].Path).GetProperty("properties").GetProperty("voice");
            Require(JsonElement.DeepEquals(standard, extended), "Voice schemas differ between the speech endpoints.");
            run.Evidence.Add(new { OpenApiVoiceSchema = standard.Clone() });
        });
        JsonElement Resolve(JsonElement schema)
        {
            if (!schema.TryGetProperty("$ref", out JsonElement reference)) return schema;

            const string prefix = "#/components/schemas/";
            string? name = reference.GetString();
            Require(name?.StartsWith(prefix, StringComparison.Ordinal) == true, "Unexpected response schema reference.");
            return root.GetProperty("components").GetProperty("schemas").GetProperty(name![prefix.Length..]);
        }

        JsonElement Catalog(string path) => Resolve(root.GetProperty("paths").GetProperty(path).GetProperty("get")
            .GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema"));

        JsonElement CheckDescriptorSchema(JsonElement schema, string key)
        {
            JsonElement fields = schema.GetProperty("properties");
            Require(fields.EnumerateObject().Select(property => property.Name).SequenceEqual([key]) &&
                schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).SequenceEqual([key]),
                "Unexpected catalog envelope.");
            JsonElement items = fields.GetProperty(key);
            Require(items.GetProperty("type").GetString() == "array", "Catalog is not an array.");
            JsonElement descriptor = Resolve(items.GetProperty("items"));
            JsonElement properties = descriptor.GetProperty("properties");
            Require(properties.EnumerateObject().Select(property => property.Name).Order().SequenceEqual(["id", "name"]) &&
                descriptor.GetProperty("required").EnumerateArray().Select(item => item.GetString()).Order().SequenceEqual(["id", "name"]) &&
                properties.GetProperty("id").GetProperty("type").GetString() == "string" &&
                properties.GetProperty("name").GetProperty("type").GetString() == "string",
                "The advertised resource ID and name must be required strings.");
            return descriptor;
        }

        run.Check("Both OpenAPI voice discovery routes advertise object descriptors", () =>
        {
            JsonElement standard = Catalog("/v1/audio/voices");
            JsonElement extended = Catalog("/tsbk/audio/voices");
            Require(JsonElement.DeepEquals(standard, extended), "Voice catalogs advertise different schemas.");
            JsonElement descriptor = CheckDescriptorSchema(standard, "voices");
            run.Evidence.Add(new { OpenApiVoiceCatalogSchema = standard.Clone(), DescriptorSchema = descriptor.Clone() });
        });
        run.Check("Both OpenAPI audio model discovery routes advertise object descriptors", () =>
        {
            JsonElement standard = Catalog("/v1/audio/models");
            JsonElement extended = Catalog("/tsbk/audio/models");
            Require(JsonElement.DeepEquals(standard, extended), "Audio model catalogs advertise different schemas.");
            JsonElement descriptor = CheckDescriptorSchema(standard, "models");
            run.Evidence.Add(new { OpenApiAudioModelCatalogSchema = standard.Clone(), DescriptorSchema = descriptor.Clone() });
        });
        foreach (string key in new[] { "effects", "equalizers", "environments" })
        {
            run.Check("OpenAPI advertises descriptor objects for Tsubaki catalog: " + key, () =>
            {
                JsonElement schema = Catalog("/tsbk/audio/" + key);
                JsonElement descriptor = CheckDescriptorSchema(schema, key);
                Require(!root.GetProperty("paths").TryGetProperty("/v1/audio/" + key, out _),
                    "A Tsubaki-only extension appeared under the standard prefix.");
                run.Evidence.Add(new { OpenApiExtendedCatalog = key, Schema = schema.Clone(), Descriptor = descriptor.Clone() });
            });
        }
        run.Check("OpenAPI preserves the optional language schema", () =>
        {
            JsonElement language = RequestSchema(routes[1].Path).GetProperty("properties").GetProperty("language");
            string?[] types = language.GetProperty("type").EnumerateArray().Select(value => value.GetString()).ToArray();
            Require(types.Length == 2 && types.Contains("string") && types.Contains("null"),
                "The language schema no longer describes a nullable string.");
        });
    }
}
