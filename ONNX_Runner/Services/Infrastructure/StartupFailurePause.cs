namespace ONNX_Runner.Services.Infrastructure;

/// <summary>Keeps an interactive startup failure visible without blocking redirected or service runs.</summary>
internal static class StartupFailurePause
{
    public static void WaitForKey()
    {
        try
        {
            if (!Environment.UserInteractive || Console.IsInputRedirected || Console.IsOutputRedirected) return;

            Console.WriteLine();
            Console.WriteLine("Press any key to exit...");
            Console.ReadKey(intercept: true);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // Preserve the original startup failure if the console disappears or stops accepting input.
        }
    }
}
