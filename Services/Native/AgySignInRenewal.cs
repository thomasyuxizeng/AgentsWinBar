using System.Diagnostics;

namespace AgentsWinBar.Services.Native;

/// <summary>
/// The outcome of one <c>agy models</c> run. It deliberately carries no output: nothing agy prints is kept or logged.
/// </summary>
public readonly record struct AgyModelsRun(int? ExitCode, TimeSpan Duration, bool TimedOut);

/// <summary>
/// Starts agy's own <c>agy models</c> (it lists models and uses none), which renews an expired Antigravity sign-in as a
/// side effect (agy rewrites its own credential; the app never writes it). Behind an interface so the client's renewal
/// logic is testable without running agy.
/// </summary>
public interface IAgySignInRenewer
{
    /// <summary>The agy executable, or null when it is not installed.</summary>
    string? FindAgyExecutable();

    /// <summary>
    /// Runs <c>&lt;executable&gt; models</c> hidden with its output discarded. Kills the process tree after
    /// <paramref name="timeout"/> or on cancellation. Never throws for a process that runs and fails.
    /// </summary>
    Task<AgyModelsRun> RunModelsAsync(string executable, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// Runs the real <c>agy models</c> command. An additional account's runner (with its own home) may also run
/// <c>agy usage --json</c> (read-only) to read that account's quota. No other agy command is ever run.
/// </summary>
public sealed class AgyModelsRunner : IAgySignInRenewer
{
    private const string ExecutableName = "agy.exe";
    private static readonly string[] ModelsArguments = ["models"];
    // NUL: agy writes a new log file per run and never prunes them; quota reads run on every refresh.
    private static readonly string[] UsageArguments = ["--log-file", "NUL", "usage", "--json"];
    /// <summary>agy usage prints well under 4 KB; anything past this is not read.</summary>
    private const int MaxUsageOutputBytes = 256 * 1024;
    private readonly IReadOnlyList<string> _arguments;
    private readonly Func<string?> _readPath;
    private readonly Func<string?> _localAppData;

    private readonly string? _home;

    internal AgyModelsRunner(string home) : this()
    {
        if (!Path.IsPathFullyQualified(home)) throw new ArgumentException("Expected an absolute account home.");
        _home = home;
    }

    public AgyModelsRunner() : this(ModelsArguments, null, null)
    {
    }

    /// <summary>Test constructor: other arguments (to run a harmless stand-in) and a fake PATH and local app data folder.</summary>
    internal AgyModelsRunner(IReadOnlyList<string> arguments, Func<string?>? readPath, Func<string?>? localAppData)
    {
        _arguments = arguments;
        _readPath = readPath ?? (() => Environment.GetEnvironmentVariable("PATH"));
        _localAppData = localAppData ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    /// <summary>
    /// agy.exe in an absolute PATH folder (relative entries, which would resolve against the working folder, are
    /// ignored), else the WinGet link %LOCALAPPDATA%\Microsoft\WinGet\Links\agy.exe (agy installs through WinGet).
    /// </summary>
    public string? FindAgyExecutable()
    {
        foreach (var entry in (_readPath() ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var folder = entry.Trim('"');
                if (!Path.IsPathFullyQualified(folder)) continue;
                var candidate = Path.Combine(folder, ExecutableName);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry is skipped.
            }
        }
        var localAppData = _localAppData();
        if (string.IsNullOrEmpty(localAppData) || !Path.IsPathFullyQualified(localAppData)) return null;
        var winGetLink = Path.Combine(localAppData, "Microsoft", "WinGet", "Links", ExecutableName);
        return File.Exists(winGetLink) ? winGetLink : null;
    }

    public async Task<AgyModelsRun> RunModelsAsync(string executable, TimeSpan timeout, CancellationToken ct)
    {
        var info = CreateStartInfo(executable);
        return await RunAsync(info, timeout, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <c>agy usage --json</c> for an additional account (never for the main sign-in) and returns what it printed,
    /// or null when it failed, timed out or printed too much. The output holds quota numbers only, no credentials.
    /// </summary>
    internal async Task<string?> RunUsageJsonAsync(string executable, TimeSpan timeout, CancellationToken ct)
    {
        if (_home == null) throw new InvalidOperationException("agy usage runs only for an additional account.");
        var info = CreateUsageStartInfo(executable);
        using var process = new Process { StartInfo = info };
        using var stopOnShutdown = RenewalProcess.Start(process, ct);
        process.StandardInput.Close();
        using var output = new MemoryStream();
        var readOutput = CopyCappedAsync(process.StandardOutput.BaseStream, output, MaxUsageOutputBytes);
        var drainError = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RenewalProcess.KillTree(process);
            await DrainQuietlyAsync(readOutput, drainError).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return null;
        }
        await DrainQuietlyAsync(readOutput, drainError).ConfigureAwait(false);
        if (process.ExitCode != 0 || !readOutput.IsCompletedSuccessfully || !readOutput.Result) return null;
        return System.Text.Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
    }

    /// <summary>Copies at most <paramref name="max"/> bytes; false when the source had more (the rest is discarded).</summary>
    private static async Task<bool> CopyCappedAsync(Stream source, Stream target, int max)
    {
        var buffer = new byte[16 * 1024];
        var total = 0;
        var overflow = false;
        int read;
        while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (total + read > max) { overflow = true; continue; }
            await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
            total += read;
        }
        return !overflow;
    }

    internal ProcessStartInfo CreateStartInfo(string executable) => CreateStartInfo(executable, _arguments);

    internal ProcessStartInfo CreateUsageStartInfo(string executable) => CreateStartInfo(executable, UsageArguments);

    private ProcessStartInfo CreateStartInfo(string executable, IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetTempPath()
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        if (_home != null)
        {
            info.Environment["AGY_CLI_FORCE_FILE_TOKEN_STORAGE"] = "1";
            info.Environment["USERPROFILE"] = info.Environment["HOME"] = _home;
        }
        return info;
    }

    private static async Task<AgyModelsRun> RunAsync(ProcessStartInfo info, TimeSpan timeout, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        using var process = new Process { StartInfo = info };
        using var stopOnShutdown = RenewalProcess.Start(process, ct);
        // Nothing is typed into it, and everything it prints is thrown away unread.
        process.StandardInput.Close();
        var drainOutput = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        var drainError = process.StandardError.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            RenewalProcess.KillTree(process);
            await DrainQuietlyAsync(drainOutput, drainError).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new(null, Stopwatch.GetElapsedTime(started), TimedOut: true);
        }
        await DrainQuietlyAsync(drainOutput, drainError).ConfigureAwait(false);
        return new(process.ExitCode, Stopwatch.GetElapsedTime(started), TimedOut: false);
    }

    private static async Task DrainQuietlyAsync(Task output, Task error)
    {
        try { await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or OperationCanceledException)
        {
            // The pipes close with the process; a straggler is abandoned.
        }
    }
}
