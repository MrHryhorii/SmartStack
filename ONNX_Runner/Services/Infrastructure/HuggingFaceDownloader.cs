using System.Diagnostics;
using ONNX_Runner.Models.Configuration;

namespace ONNX_Runner.Services.Infrastructure;

/// <summary>
/// A universal utility for automatically downloading AI models from Hugging Face.
/// Used for fetching both OpenVoice (Tone Extractor/Color) and Piper TTS models.
/// </summary>
public static class HuggingFaceDownloader
{
    // Reusing a single HttpClient instance is a C# best practice to prevent socket exhaustion
    private static readonly HttpClient _httpClient = CreateHttpClient();

    /// <summary>Creates the shared model-download client with the project's identifying User-Agent.</summary>
    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(ModelSettings.DefaultDownloadTimeoutSeconds)
        };
        // A custom User-Agent identifies your project to the Hugging Face servers
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ONNX-CSharp-Server/1.0");
        return client;
    }

    /// <summary>Sets model-download timeouts once at startup, before the first request.</summary>
    public static void ConfigureTimeout(int timeoutSeconds)
    {
        const int maximumSeconds = int.MaxValue / 1000;
        if (timeoutSeconds > maximumSeconds)
        {
            throw new InvalidOperationException(
                $"Invalid server setting 'ModelSettings:DownloadTimeoutSeconds': must not exceed {maximumSeconds} seconds; zero or negative disables the timeout.");
        }

        _httpClient.Timeout = timeoutSeconds <= 0 ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(timeoutSeconds);
    }

    /// <summary>
    /// Downloads a file asynchronously and displays live progress only in an interactive console.
    /// The completed file is moved into place only after the download succeeds.
    /// </summary>
    public static Task DownloadFileAsync(string fileUrl, string destinationPath, string fileName, string modelDescription) =>
        DownloadFileAsync(fileUrl, destinationPath, fileName, modelDescription, CancellationToken.None);

    /// <summary>
    /// Downloads with caller cancellation and a body inactivity timeout using the shared client's timeout.
    /// Caller cancellation is propagated after partial-file cleanup; other failures are logged.
    /// </summary>
    public static async Task DownloadFileAsync(string fileUrl, string destinationPath, string fileName, string modelDescription,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        bool interactiveOutput = !Console.IsOutputRedirected;
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"\n[DOWNLOAD] Fetching {modelDescription} model ({fileName})...");
        Console.ResetColor();

        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        string partialPath = destinationPath + ".partial";
        TimeSpan inactivityTimeout = _httpClient.Timeout;
        using var downloadCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken downloadToken = downloadCancellation.Token;

        try
        {
            if (File.Exists(partialPath))
            {
                File.Delete(partialPath);
            }

            // CRITICAL ARCHITECTURE NOTE: HttpCompletionOption.ResponseHeadersRead
            // Ensures we start streaming the file chunks directly to the disk, rather than
            // downloading the entire model into RAM first.
            using var response = await _httpClient.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, downloadToken);
            response.EnsureSuccessStatusCode();

            // ResponseHeadersRead leaves the body outside HttpClient.Timeout.
            // Refresh this deadline after each saved chunk so active large downloads can finish.
            downloadCancellation.CancelAfter(inactivityTimeout);

            long totalBytes = response.Content.Headers.ContentLength ?? -1L;
            bool canReportProgress = interactiveOutput && totalBytes > 0;

            long totalRead = 0L;
            var buffer = new byte[8192];
            var stopwatch = Stopwatch.StartNew();

            await using (var contentStream = await response.Content.ReadAsStreamAsync(downloadToken))
            await using (var fileStream = new FileStream(
                partialPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                8192,
                useAsync: true))
            {
                while (true)
                {
                    int read = await contentStream.ReadAsync(buffer.AsMemory(), downloadToken);
                    if (read == 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), downloadToken);
                    totalRead += read;
                    downloadCancellation.CancelAfter(inactivityTimeout);

                    if (canReportProgress && stopwatch.ElapsedMilliseconds > 100)
                    {
                        DrawProgressBar(totalRead, totalBytes);
                        stopwatch.Restart();
                    }
                }

                await fileStream.FlushAsync(downloadToken);
            }

            downloadToken.ThrowIfCancellationRequested();

            if (canReportProgress)
            {
                DrawProgressBar(totalBytes, totalBytes);
            }

            File.Move(partialPath, destinationPath, overwrite: true);

            Console.ForegroundColor = ConsoleColor.Green;
            if (interactiveOutput) Console.WriteLine();
            Console.WriteLine($"[SUCCESS] {fileName} downloaded successfully.");
            Console.ResetColor();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            if (interactiveOutput) Console.WriteLine();
            Console.WriteLine($"[DOWNLOAD] Cancelled: {fileName}.");
            Console.ResetColor();
            throw;
        }
        catch (Exception ex)
        {
            string reason = ex is OperationCanceledException && downloadCancellation.IsCancellationRequested
                ? $"No download progress for {inactivityTimeout.TotalSeconds:0.###} s."
                : ex.Message;
            Console.ForegroundColor = ConsoleColor.Red;
            if (interactiveOutput) Console.WriteLine();
            Console.WriteLine($"[ERROR] Failed to download {fileName}: {reason}");
            Console.ResetColor();
        }
        finally
        {
            if (File.Exists(partialPath))
            {
                File.Delete(partialPath);
            }
        }
    }

    /// <summary>Updates the console progress bar from downloaded and expected byte counts.</summary>
    private static void DrawProgressBar(long current, long total)
    {
        const int barSize = 50;
        double progress = Math.Clamp((double)current / total, 0.0, 1.0);
        int filled = (int)(progress * barSize);
        int empty = barSize - filled;

        Console.Write("\r   Progress: [");
        Console.ForegroundColor = ConsoleColor.Magenta;
        Console.Write(new string('#', filled));
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.Write(new string('-', empty));
        Console.ResetColor();
        Console.Write($"] {progress:P1} ({current / 1024 / 1024} MB / {total / 1024 / 1024} MB)");
    }
}
