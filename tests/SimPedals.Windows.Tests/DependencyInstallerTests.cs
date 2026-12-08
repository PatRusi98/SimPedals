using System.Net;
using System.Security.Cryptography;
using SimPedals.Windows.Dependencies;

namespace SimPedals.Windows.Tests;

public class DependencyInstallerTests : IDisposable
{
    private static readonly byte[] Payload = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SimPedalsDepTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (DirectoryNotFoundException) { }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    private static PinnedInstaller Pin(byte[] payload, string? sha = null, string url = "https://example.test/dl/setup.exe") =>
        new("Test", new Uri(url), sha ?? Hash(payload), payload.Length, new Version(1, 2, 3), "https://example.test/manual");

    private DependencyInstaller Create(FakeHandler h, Func<string, Task<int?>> runner) =>
        new(new HttpClient(h), _dir, runner);

    private bool AnyFiles() => Directory.Exists(_dir) && Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories).Any();

    [Fact]
    public async Task Correct_hash_hands_downloaded_installer_to_runner_and_cleans_up()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        string? path = null;
        byte[]? content = null;
        var installer = Create(h, p => { path = p; content = File.ReadAllBytes(p); return Task.FromResult<int?>(0); });

        var outcome = await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.Installed, outcome);
        Assert.Equal("TestSetup.exe", Path.GetFileName(path));
        Assert.Equal(Payload, content);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }

    [Fact]
    public async Task Hash_comparison_is_case_insensitive()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        var outcome = await installer.InstallAsync(Pin(Payload, Hash(Payload).ToLowerInvariant()), null, TestContext.Current.CancellationToken);
        Assert.Equal(InstallOutcome.Installed, outcome);
    }

    [Fact]
    public async Task Hash_mismatch_deletes_file_and_never_runs()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var ran = false;
        var installer = Create(h, _ => { ran = true; return Task.FromResult<int?>(0); });

        var outcome = await installer.InstallAsync(Pin(Payload, new string('A', 64)), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.HashMismatch, outcome);
        Assert.False(ran);
        Assert.False(AnyFiles());
    }

    [Fact]
    public async Task Wrong_length_is_a_hash_mismatch()
    {
        var h = new FakeHandler(_ => Ok(Payload.Take(4000).ToArray()));
        var ran = false;
        var installer = Create(h, _ => { ran = true; return Task.FromResult<int?>(0); });

        var outcome = await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.HashMismatch, outcome);
        Assert.False(ran);
        Assert.False(AnyFiles());
    }

    [Fact]
    public async Task Oversized_download_is_aborted_and_deleted()
    {
        var h = new FakeHandler(_ => Ok(Payload.Concat(Payload).ToArray()));
        var ran = false;
        var installer = Create(h, _ => { ran = true; return Task.FromResult<int?>(0); });

        var outcome = await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.DownloadFailed, outcome);
        Assert.False(ran);
        Assert.False(AnyFiles());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("ZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZZ")]
    public async Task Unpinned_hash_returns_NotPinned_without_any_request(string sha)
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult<int?>(0));

        var outcome = await installer.InstallAsync(Pin(Payload, sha), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.NotPinned, outcome);
        Assert.Equal(0, h.Requests);
    }

    [Fact]
    public async Task Non_https_url_is_rejected_without_request()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult<int?>(0));

        var outcome = await installer.InstallAsync(Pin(Payload, url: "http://example.test/setup.exe"), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.DownloadFailed, outcome);
        Assert.Equal(0, h.Requests);
    }

    [Fact]
    public async Task File_name_is_fixed_and_independent_of_the_url()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        string? path = null;
        var installer = Create(h, p => { path = p; return Task.FromResult<int?>(0); });

        await installer.InstallAsync(Pin(Payload, url: "https://example.test/a/..%5C..%5Cevil:name.exe?x=1"), null, TestContext.Current.CancellationToken);

        Assert.Equal("TestSetup.exe", Path.GetFileName(path));
        Assert.StartsWith(_dir, path);
    }

    [Fact]
    public async Task Relative_url_is_DownloadFailed_without_throwing()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        var relative = Pin(Payload) with { Url = new Uri("/relative/setup.exe", UriKind.Relative) };
        var outcome = await installer.InstallAsync(relative, null, TestContext.Current.CancellationToken);
        Assert.Equal(InstallOutcome.DownloadFailed, outcome);
        Assert.Equal(0, h.Requests);
    }

    [Fact]
    public async Task Http_timeout_without_cancellation_is_DownloadFailed()
    {
        var h = new FakeHandler(_ => throw new TaskCanceledException("timeout"));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        Assert.Equal(InstallOutcome.DownloadFailed, await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Verified_file_is_locked_against_write_and_delete_while_the_runner_runs()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var checks = 0;
        var installer = Create(h, p =>
        {
            Assert.Throws<IOException>(() => File.OpenWrite(p).Dispose());
            Assert.Throws<IOException>(() => File.Delete(p));
            Assert.Equal(Payload, File.ReadAllBytes(p));
            checks++;
            return Task.FromResult<int?>(0);
        });

        Assert.Equal(InstallOutcome.Installed, await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken));
        Assert.Equal(1, checks);
        Assert.False(AnyFiles());
    }

    [Fact]
    public async Task Cancellation_during_hashing_propagates_and_removes_the_directory()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var ran = false;
        var installer = Create(h, _ => { ran = true; return Task.FromResult<int?>(0); });
        using var cts = new CancellationTokenSource();
        installer.BeforeVerify = async (_, _) => await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(Pin(Payload), null, cts.Token));

        Assert.False(ran);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Cancellation_while_hashing_with_a_real_cancelled_token_removes_the_directory()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        using var cts = new CancellationTokenSource();
        installer.BeforeVerify = (_, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(Pin(Payload), null, cts.Token));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task IOException_during_verify_is_DownloadFailed_and_removes_the_directory()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var ran = false;
        var installer = Create(h, _ => { ran = true; return Task.FromResult<int?>(0); });
        installer.BeforeVerify = (_, _) => throw new IOException("disk error");

        var outcome = await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken);

        Assert.Equal(InstallOutcome.DownloadFailed, outcome);
        Assert.False(ran);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public async Task Http_error_status_is_DownloadFailed()
    {
        var h = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        Assert.Equal(InstallOutcome.DownloadFailed, await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Request_exception_is_DownloadFailed()
    {
        var h = new FakeHandler(_ => throw new HttpRequestException("boom"));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        Assert.Equal(InstallOutcome.DownloadFailed, await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(0, InstallOutcome.Installed)]
    [InlineData(3010, InstallOutcome.RebootRequired)]
    [InlineData(1, InstallOutcome.InstallerFailed)]
    [InlineData(null, InstallOutcome.Declined)]
    public async Task Runner_result_maps_to_outcome_and_temp_is_deleted(int? exit, InstallOutcome expected)
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult(exit));
        Assert.Equal(expected, await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken));
        Assert.False(AnyFiles());
    }

    [Fact]
    public async Task Runner_exception_is_InstallerFailed()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => throw new System.ComponentModel.Win32Exception(2));
        Assert.Equal(InstallOutcome.InstallerFailed, await installer.InstallAsync(Pin(Payload), null, TestContext.Current.CancellationToken));
        Assert.False(AnyFiles());
    }

    [Fact]
    public async Task Progress_is_reported_between_0_and_1_ending_at_1()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var values = new List<double>();
        var installer = Create(h, _ => Task.FromResult<int?>(0));

        await installer.InstallAsync(Pin(Payload), new SyncProgress(values.Add), TestContext.Current.CancellationToken);

        Assert.NotEmpty(values);
        Assert.All(values, v => Assert.InRange(v, 0.0, 1.0));
        Assert.Equal(1.0, values[^1]);
    }

    [Fact]
    public async Task Cancellation_throws_OperationCanceledException_and_leaves_no_files()
    {
        var h = new FakeHandler(_ => Ok(Payload));
        var installer = Create(h, _ => Task.FromResult<int?>(0));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.InstallAsync(Pin(Payload), null, cts.Token));
        Assert.False(AnyFiles());
    }

    [Fact]
    public void IsAcceptable_checks_minimum_version()
    {
        var p = Pin(Payload);
        Assert.False(DependencyInstaller.IsAcceptable(null, p));
        Assert.True(DependencyInstaller.IsAcceptable(new Version(1, 2, 3), p));
        Assert.True(DependencyInstaller.IsAcceptable(new Version(2, 0), p));
        Assert.False(DependencyInstaller.IsAcceptable(new Version(1, 2, 2), p));
    }

    [Fact]
    public void Manifest_values_are_pinned_per_ruling()
    {
        Assert.Equal(5302312, DependencyManifest.VJoy.ExpectedSize);
        Assert.Equal(8078016, DependencyManifest.HidHide.ExpectedSize);
        Assert.Equal(new Version(2, 1, 9), DependencyManifest.VJoy.MinimumVersion);
        Assert.Equal(new Version(1, 5, 0), DependencyManifest.HidHide.MinimumVersion);
        Assert.All(new[] { DependencyManifest.VJoy, DependencyManifest.HidHide }, p => Assert.Equal("https", p.Url.Scheme));
        Assert.Equal("EF569A3105CD301B89580F18F60C66B339E95296ACF2C0DFCAF4B4BBF8AB68FE", DependencyManifest.VJoy.Sha256);
        Assert.Equal("F4BBBCB82E6258641B887C74BC81C4C5F66E4AA811808DFC304347687B7605F6", DependencyManifest.HidHide.Sha256);
        Assert.All(new[] { DependencyManifest.VJoy, DependencyManifest.HidHide },
            p => Assert.Matches("^[0-9A-Fa-f]{64}$", p.Sha256));
    }

    private sealed class SyncProgress(Action<double> a) : IProgress<double>
    {
        public void Report(double value) => a(value);
    }
}
