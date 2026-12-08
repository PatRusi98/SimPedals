using System.Diagnostics;
using System.Security.Cryptography;

namespace SimPedals.Windows.Dependencies;

public enum InstallOutcome { Installed, HashMismatch, DownloadFailed, Declined, InstallerFailed, RebootRequired, NotPinned }

/// <summary>Downloads a pinned installer over HTTPS, verifies size and SHA-256, then runs it elevated with its normal UI.</summary>
/// <remarks>
/// The installer runs from a user-writable temp directory, so DLL side-loading by a same-user process remains a
/// residual risk, equivalent to running it from Downloads. The exe itself is locked (no write/delete) during the run.
/// </remarks>
public sealed class DependencyInstaller
{
    private const int ExitRebootRequired = 3010; // ERROR_SUCCESS_REBOOT_REQUIRED

    private readonly HttpClient _http;
    private readonly string _downloadDir;
    private readonly Func<string, Task<int?>> _run;

    public DependencyInstaller(HttpClient http, string downloadDir)
        : this(http, downloadDir, exe => Elevation.RunElevatedAsync(exe, "", ProcessWindowStyle.Normal)) { }

    internal DependencyInstaller(HttpClient http, string downloadDir, Func<string, Task<int?>> run)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrEmpty(downloadDir);
        ArgumentNullException.ThrowIfNull(run);
        _http = http;
        _downloadDir = downloadDir;
        _run = run;
    }

    /// <summary>True when <paramref name="installed"/> is known and at least the pinned minimum version.</summary>
    public static bool IsAcceptable(Version? installed, PinnedInstaller p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return installed is not null && installed >= p.MinimumVersion;
    }

    /// <summary>Never throws except <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled.</summary>
    public async Task<InstallOutcome> InstallAsync(PinnedInstaller p, IProgress<double>? progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(p);
        if (!IsValidSha256(p.Sha256)) return InstallOutcome.NotPinned;

        string? tempDir = null;
        FileStream? locked = null;
        try
        {
            string path;
            try
            {
                if (!p.Url.IsAbsoluteUri || p.Url.Scheme != Uri.UriSchemeHttps) return InstallOutcome.DownloadFailed;

                tempDir = Path.Combine(_downloadDir, Path.GetRandomFileName());
                path = Path.Combine(tempDir, p.Name + "Setup.exe"); // fixed name: the hash pins the content
                Directory.CreateDirectory(tempDir);
                if (!await DownloadAsync(p, path, progress, ct).ConfigureAwait(false)) return InstallOutcome.DownloadFailed;

                // Hold this handle (readers only, no write/delete sharing) from hashing until the runner returns.
                locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                if (!await VerifyAsync(p, locked, ct).ConfigureAwait(false)) return InstallOutcome.HashMismatch;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return InstallOutcome.DownloadFailed; // includes HttpClient timeouts (TaskCanceledException without ct)
            }

            ct.ThrowIfCancellationRequested();
            int? exit;
            try
            {
                exit = await _run(path).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return InstallOutcome.InstallerFailed;
            }

            return exit switch
            {
                null => InstallOutcome.Declined,
                0 => InstallOutcome.Installed,
                ExitRebootRequired => InstallOutcome.RebootRequired,
                _ => InstallOutcome.InstallerFailed,
            };
        }
        finally
        {
            if (locked is not null) await locked.DisposeAsync().ConfigureAwait(false); // on every path, before cleanup
            if (tempDir is not null) TryDelete(tempDir);
        }
    }

    /// <summary>Streams the file; false if the server sent more than the expected size or a non-success status.</summary>
    private async Task<bool> DownloadAsync(PinnedInstaller p, string path, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await _http.GetAsync(p.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return false;
        if (response.Content.Headers.ContentLength > p.ExpectedSize) return false;

        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > p.ExpectedSize) return false;
            await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report((double)total / p.ExpectedSize);
        }
        return true;
    }

    /// <summary>Test seam: runs at the start of verification.</summary>
    internal Func<FileStream, CancellationToken, Task>? BeforeVerify { get; set; }

    private async Task<bool> VerifyAsync(PinnedInstaller p, FileStream file, CancellationToken ct)
    {
        if (BeforeVerify is not null) await BeforeVerify(file, ct).ConfigureAwait(false);
        if (file.Length != p.ExpectedSize) return false;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
        return string.Equals(hash, p.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsValidSha256(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);

    private static void TryDelete(string dir)
    {
        try { Directory.Delete(dir, true); }
        catch (Exception) { /* best effort */ }
    }
}
