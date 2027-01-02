using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ONNX_Runner.Endpoints;
using ONNX_Runner.Models.Audio;
using ONNX_Runner.Models.Configuration;
using ONNX_Runner.Models.Requests;
using ONNX_Runner.Models.Responses;
using System.Reflection;
using ONNX_Runner.Services.Infrastructure;
using static TestRun;

internal static class DiscoveryRouteChecks
{
    internal static async Task Run(TestRun run)
    {
        const int permitLimit = 4;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(NativeAudioDependencies.Detect());
        builder.Services.AddSingleton(new ClonerSettings());
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy("ip_limit", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0
                }));
        });
        await using var app = builder.Build();

        // Dispatch through routing and rate limiting in memory without opening a socket
        // or initializing inference models.
        var pipeline = new ApplicationBuilder(app.Services);
        pipeline.UseRouting();
        pipeline.UseRateLimiter();
        IEndpointRouteBuilder? routeBuilder = null;
        pipeline.UseEndpoints(routes =>
        {
            InfoEndpoints.MapCompatibilityRoutes(routes);
            InfoEndpoints.MapExtendedCatalogRoutes(routes);
            routeBuilder = routes;
        });
        RequestDelegate dispatch = pipeline.Build();
        RouteEndpoint[] endpoints = routeBuilder!.DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();

        var expectedRoutes = new (string Path, string Name, string? Policy)[]
        {
            ("/v1/models", "GetModels", "ip_limit"),
            ("/v1/models/{id}", "GetModelById", "ip_limit"),
            ("/v1/health", "GetV1Health", null),
            ("/v1/audio/voices", "GetV1Voices", "ip_limit"),
            ("/v1/audio/models", "GetV1AudioModels", "ip_limit"),
            ("/tsbk/models", "GetTsubakiModels", "ip_limit"),
            ("/tsbk/models/{id}", "GetTsubakiModelById", "ip_limit"),
            ("/tsbk/health", "GetTsubakiHealth", null),
            ("/tsbk/audio/voices", "GetVoices", "ip_limit"),
            ("/tsbk/audio/models", "GetTsubakiAudioModels", "ip_limit"),
            ("/tsbk/audio/effects", "GetEffects", "ip_limit"),
            ("/tsbk/audio/equalizers", "GetEqualizers", "ip_limit"),
            ("/tsbk/audio/environments", "GetEnvironments", "ip_limit")
        };
        run.Check("Discovery routes are registered exactly once", () =>
            Require(endpoints.Length == expectedRoutes.Length, "Unexpected or duplicate compatibility routes."));
        foreach (var (path, name, policy) in expectedRoutes)
        {
            run.Check("Discovery route metadata: " + path, () =>
            {
                RouteEndpoint endpoint = endpoints.Single(route => route.RoutePattern.RawText == path);
                Require(endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == name,
                    "Endpoint name changed or is not unique.");
                Require(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.SequenceEqual(["GET"]) == true,
                    "Discovery route must support GET.");
                Require(endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == policy,
                    "Unexpected rate limit policy.");
            });
        }

        async Task<(int Status, string? ContentType, string Body)> Get(string path, int client)
        {
            await using var scope = app.Services.CreateAsyncScope();
            await using var body = new MemoryStream();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Connection.RemoteIpAddress = IPAddress.Parse($"192.0.2.{client}");
            context.Request.Method = HttpMethods.Get;
            context.Request.Path = path;
            context.Response.Body = body;
            await dispatch(context);
            return (context.Response.StatusCode, context.Response.ContentType, Encoding.UTF8.GetString(body.ToArray()));
        }

        await run.CheckAsync("Model listing is identical under both API base URLs", async () =>
        {
            var standard = await Get("/v1/models", 1);
            var extended = await Get("/tsbk/models", 1);
            Require(standard == extended && standard.Status == 200 &&
                standard.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true,
                "Model listing differs between API prefixes.");
            using var json = JsonDocument.Parse(standard.Body);
            using var expected = JsonDocument.Parse("""
                {"object":"list","data":[{"id":"tts-1","object":"model","created":1699043956,"owned_by":"system"}]}
                """);
            Require(JsonElement.DeepEquals(json.RootElement, expected.RootElement), "The existing model list contract changed.");
            run.Evidence.Add(new { LegacyModelCatalog = json.RootElement.Clone() });
        });
        await run.CheckAsync("Known model details are identical under both API base URLs", async () =>
        {
            var standard = await Get("/v1/models/tts-1", 2);
            var extended = await Get("/tsbk/models/tts-1", 2);
            Require(standard == extended && standard.Status == 200, "Model details differ between API prefixes.");
            using var details = JsonDocument.Parse(standard.Body);
            var listing = await Get("/tsbk/models", 2);
            using var models = JsonDocument.Parse(listing.Body);
            Require(JsonElement.DeepEquals(details.RootElement, models.RootElement.GetProperty("data")[0]),
                "Model details differ from the listing.");
        });
        foreach (string id in new[] { "unknown", "TTS-1", "tts-2" })
        {
            await run.CheckAsync("Unknown model is rejected under both API prefixes: " + id, async () =>
            {
                var standard = await Get("/v1/models/" + id, 3);
                var extended = await Get("/tsbk/models/" + id, 4);
                Require(standard == extended && standard.Status == 404, "Unknown model handling changed.");
            });
        }
        await run.CheckAsync("Audio model discovery uses the same logical model under both prefixes", async () =>
        {
            var standard = await Get("/v1/audio/models", 11);
            var extended = await Get("/tsbk/audio/models", 11);
            Require(standard == extended && standard.Status == 200 &&
                standard.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true,
                "Audio model discovery differs between API prefixes.");
            using var json = JsonDocument.Parse(standard.Body);
            using var expected = JsonDocument.Parse("""{"models":[{"id":"tts-1","name":"tts-1"}]}""");
            Require(JsonElement.DeepEquals(json.RootElement, expected.RootElement), "Audio model discovery has the wrong contract.");

            // The logical model is advertised even without an initialized synthesis pipeline, like /models.
            string id = json.RootElement.GetProperty("models")[0].GetProperty("id").GetString()!;
            var listing = await Get("/v1/models", 11);
            var detail = await Get("/tsbk/models/" + id, 11);
            using var legacy = JsonDocument.Parse(listing.Body);
            using var details = JsonDocument.Parse(detail.Body);
            Require(listing.Status == 200 && detail.Status == 200 &&
                legacy.RootElement.GetProperty("data")[0].GetProperty("id").GetString() == id &&
                details.RootElement.GetProperty("id").GetString() == id,
                "The audio catalog advertised a different or unavailable logical model ID.");
            Require(new OpenAiSpeechRequest { Input = "Ready." }.Model == id &&
                new TsubakiSpeechRequest { Input = "Ready." }.Model == id,
                "The logical ID differs from the speech request defaults.");
            run.Evidence.Add(new { AudioModelCatalog = json.RootElement.Clone(), StandardPath = "/v1/audio/models", ExtendedPath = "/tsbk/audio/models" });
        });
        run.Check("Static audio model catalog reuses a read-only collection", () =>
        {
            var models = InfoEndpoints.GetAudioModels().Value!.Models;
            Require(models is ICollection<ResourceDescriptor> { IsReadOnly: true } &&
                ReferenceEquals(models, InfoEndpoints.GetAudioModels().Value!.Models),
                "The static audio model catalog is mutable or rebuilt for each request.");
        });
        await run.CheckAsync("Both health routes retain liveness and readiness semantics without a model", async () =>
        {
            var standard = await Get("/v1/health", 5);
            var extended = await Get("/tsbk/health", 5);
            Require(standard.Status == 200 && extended.Status == 200 &&
                standard.ContentType == extended.ContentType, "Health response status or content type differs.");
            using var standardJson = JsonDocument.Parse(standard.Body);
            using var extendedJson = JsonDocument.Parse(extended.Body);
            foreach (var json in new[] { standardJson.RootElement, extendedJson.RootElement })
            {
                Require(json.GetProperty("status").GetString() == "ok" &&
                    !json.GetProperty("synthesisReady").GetBoolean(), "Liveness was confused with synthesis readiness.");
                Require(json.GetProperty("timestamp").TryGetDateTimeOffset(out _), "Missing health timestamp.");
            }
            foreach (string property in new[] { "status", "service", "version", "synthesisReady" })
                Require(JsonElement.DeepEquals(standardJson.RootElement.GetProperty(property),
                    extendedJson.RootElement.GetProperty(property)), "Health property differs: " + property);
        });
        await run.CheckAsync("Both voice routes return the same empty catalog when synthesis is unavailable", async () =>
        {
            var standard = await Get("/v1/audio/voices", 8);
            var extended = await Get("/tsbk/audio/voices", 8);
            Require(standard == extended && standard.Status == 200 &&
                standard.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true,
                "The two voice discovery routes differ.");
            using var json = JsonDocument.Parse(standard.Body);
            Require(json.RootElement.GetProperty("voices").GetArrayLength() == 0, "A degraded server advertised phantom voices.");
        });

        // Exercise the production catalog builder without loading native inference sessions.
        var createCatalog = typeof(InfoEndpoints).GetMethod("CreateVoiceCatalog", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<bool, bool, IEnumerable<string>?, VoiceCatalogResponse>>();
        var catalogCases = new (string Name, bool Ready, bool Cloning, string[]? Loaded, string[] Expected)[]
        {
            ("degraded", false, false, ["healthy"], []),
            ("base only", true, false, ["healthy", "piper_base"], ["piper_base"]),
            ("cloning unavailable", true, true, null, ["piper_base"]),
            ("cloning available", true, true, ["piper_base", "healthy", "alloy"], ["alloy", "healthy", "piper_base"]),
            ("user-owned voice name", true, true, ["My Voice_v2"], ["My Voice_v2", "piper_base"]),
            ("duplicate IDs", true, true, ["piper_base", "alloy", "ALLOY", "healthy"], ["alloy", "healthy", "piper_base"])
        };
        foreach (var item in catalogCases)
        {
            run.Check("Voice catalog preserves availability and stable IDs: " + item.Name, () =>
            {
                VoiceCatalogResponse catalog = createCatalog(item.Ready, item.Cloning, item.Loaded);
                Require(catalog.Voices.Select(voice => voice.Id).SequenceEqual(item.Expected),
                    "Available voice IDs or ordering changed.");
                JsonElement payload = JsonSerializer.SerializeToElement(catalog);
                foreach (JsonElement voice in payload.GetProperty("voices").EnumerateArray())
                    Require(voice.GetProperty("id").GetString() == voice.GetProperty("name").GetString() &&
                        voice.EnumerateObject().Count() == 2, "Voice descriptors must expose only ID and display name.");
                run.Evidence.Add(new { VoiceCatalogCase = item.Name, Payload = payload });
            });
        }

        var extendedCatalogs = new (string Key, string[] Ids, string[] Names)[]
        {
            ("effects", Enum.GetNames<VoiceEffectType>(),
                ["None", "Telephone", "Overdrive", "Bitcrusher", "Ring Modulator", "Harmonizer", "Robot", "Flanger", "Chorus",
                 "Decoder Glitch", "Tactical Radio", "Lo-Fi Tape", "FM Radio", "G.711 μ-law", "G.711 A-law"]),
            ("equalizers", AudioEqualizerProfiles.Ids.ToArray(),
                ["Wearable", "Phone Speaker", "Headphones", "Small Bluetooth Speaker", "Medium Bluetooth Speaker",
                 "Home Entertainment", "Car Speakers", "Telephone Line"]),
            ("environments", Enum.GetNames<SpatialEnvironment>(),
                ["None", "Room", "Living Room", "Bathroom", "Stage", "Concrete Hall", "Hangar", "Cathedral", "Stadium", "Dungeon",
                 "Tunnel", "Cave", "Sewer Pipe", "Alley", "Forest", "Canyon", "Swimming Pool", "Underwater", "Deep Water", "Muffled",
                 "Inner Voice", "Reverb", "Echo", "Dual Echo"])
        };
        foreach (var catalog in extendedCatalogs)
        {
            await run.CheckAsync("Extended catalog retains IDs, names and order: " + catalog.Key, async () =>
            {
                var result = await Get("/tsbk/audio/" + catalog.Key, 9);
                Require(result.Status == 200 && result.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true,
                    "Catalog should be available without synthesis models.");
                using var json = JsonDocument.Parse(result.Body);
                JsonElement root = json.RootElement;
                Require(root.EnumerateObject().Select(property => property.Name).SequenceEqual([catalog.Key]),
                    "Catalog envelope changed.");
                JsonElement[] descriptors = root.GetProperty(catalog.Key).EnumerateArray().ToArray();
                Require(descriptors.Select(item => item.GetProperty("id").GetString()).SequenceEqual(catalog.Ids) &&
                    descriptors.Select(item => item.GetProperty("name").GetString()).SequenceEqual(catalog.Names) &&
                    descriptors.All(item => item.EnumerateObject().Count() == 2), "Catalog IDs, display names or ordering changed.");
                run.Evidence.Add(new { ExtendedCatalog = catalog.Key, Payload = root.Clone() });

                // Keep resource IDs usable as the original synthesis parameters.
                foreach (string id in catalog.Ids)
                {
                    var dto = new TsubakiSpeechRequest { Input = "Ready." };
                    switch (catalog.Key)
                    {
                        case "effects": dto.Effect = id; break;
                        case "environments": dto.Environment = id; break;
                        case "equalizers": dto.Equalizer = [id]; break;
                    }
                    var (request, error) = TsubakiRequestAdapter.ToSynthesisRequest(dto);
                    Require(error == null && request != null && (catalog.Key switch
                    {
                        "effects" => request.Effect == id && Enum.TryParse<VoiceEffectType>(id, out _),
                        "environments" => request.Environment == id && Enum.TryParse<SpatialEnvironment>(id, out _),
                        "equalizers" => request.Equalizer!.SequenceEqual([id]) && AudioEqualizerProfiles.Find(id) != null,
                        _ => false
                    }), "An advertised ID was not usable in the synthesis request: " + id);
                }
            });
            await run.CheckAsync("Extended catalog has no OpenAI alias: " + catalog.Key, async () =>
                Require((await Get("/v1/audio/" + catalog.Key, 10)).Status == 404, "A Tsubaki-only extension leaked into /v1."));
        }
        run.Check("Static audio catalogs reuse read-only descriptor collections", () =>
        {
            IReadOnlyList<ResourceDescriptor>[] lists =
            [InfoEndpoints.GetEffects().Value!.Effects, InfoEndpoints.GetEqualizers().Value!.Equalizers,
             InfoEndpoints.GetEnvironments().Value!.Environments];
            Require(lists.All(list => list is ICollection<ResourceDescriptor> { IsReadOnly: true }) &&
                ReferenceEquals(lists[0], InfoEndpoints.GetEffects().Value!.Effects) &&
                ReferenceEquals(lists[1], InfoEndpoints.GetEqualizers().Value!.Equalizers) &&
                ReferenceEquals(lists[2], InfoEndpoints.GetEnvironments().Value!.Environments),
                "The static catalog is mutable or rebuilt on each request.");
        });

        await run.CheckAsync("Discovery routes share the same per-IP rate limit across prefixes and resources", async () =>
        {
            foreach (string path in new[] { "/v1/models", "/tsbk/audio/voices", "/tsbk/audio/effects", "/tsbk/audio/equalizers" })
                Require((await Get(path, 6)).Status == 200, "Discovery request was rejected before the shared limit.");
            foreach (string path in new[] { "/v1/models", "/tsbk/models/tts-1", "/tsbk/models", "/v1/models/tts-1", "/v1/audio/voices", "/tsbk/audio/voices", "/v1/audio/models", "/tsbk/audio/models", "/tsbk/audio/effects", "/tsbk/audio/equalizers", "/tsbk/audio/environments" })
                Require((await Get(path, 6)).Status == 429, "A route bypassed the shared limit.");
            foreach (string path in new[] { "/v1/health", "/tsbk/health" })
                Require((await Get(path, 6)).Status == 200, "A saturated discovery quota blocked health probes.");
            Require((await Get("/tsbk/models", 7)).Status == 200, "Another client inherited the saturated IP quota.");
        });
        await run.CheckAsync("Audio model aliases consume the shared per-IP quota", async () =>
        {
            foreach (string path in new[] { "/v1/audio/models", "/tsbk/audio/models", "/v1/models", "/tsbk/audio/voices" })
                Require((await Get(path, 12)).Status == 200, "A discovery route was rejected before the shared limit.");
            foreach (string path in new[] { "/tsbk/audio/models", "/v1/audio/models", "/tsbk/models", "/tsbk/audio/effects" })
                Require((await Get(path, 12)).Status == 429, "Audio model discovery did not consume the shared limit.");
        });
    }
}
