namespace ONNX_Runner.Models.Configuration;

/// <summary>
/// Cross-Origin Resource Sharing (CORS) configuration for frontend integration.
/// </summary>
public class CorsSettings
{
    /// <summary>
    /// If true, allows API requests from anywhere (including local HTML files or any web domain).
    /// If false, the server will strictly accept requests ONLY from the domains listed in AllowedOrigins.
    /// </summary>
    public bool AllowAnyOrigin { get; set; } = true;

    /// <summary>
    /// A list of allowed trusted domains (e.g., ["https://my-frontend.com"]). 
    /// Only active if AllowAnyOrigin is false.
    /// </summary>
    public string[] AllowedOrigins { get; set; } =
    [
        "http://localhost:3000",
        "http://127.0.0.1:3000",
        "http://localhost:8000",
        "http://127.0.0.1:8000",
        "http://localhost:5001",
        "http://127.0.0.1:5001",
        "http://localhost:11434",
        "http://127.0.0.1:11434",
        "http://localhost:7860",
        "http://127.0.0.1:7860",
        "http://localhost:1234",
        "http://127.0.0.1:1234",
        "http://localhost:8080",
        "http://127.0.0.1:8080",
        "http://localhost:3001",
        "http://127.0.0.1:3001",
        "http://localhost:3210",
        "http://127.0.0.1:3210",
        "http://localhost:1337",
        "http://127.0.0.1:1337",
        "http://localhost:5173",
        "http://127.0.0.1:5173",
        "https://hoppscotch.io",
        "https://chat.openai.com"
    ];
}
