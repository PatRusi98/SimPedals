namespace SimPedals.Windows.Dependencies;

/// <summary>A pinned third-party installer: where to get it, what it must look like, and the version we accept.</summary>
/// <param name="Sha256">Expected SHA-256 as 64 hex characters; empty means "not pinned yet" and blocks installation.</param>
/// <param name="ExpectedSize">Exact size in bytes of the installer file.</param>
public sealed record PinnedInstaller(
    string Name, Uri Url, string Sha256, long ExpectedSize, Version MinimumVersion, string ManualPage);

public static class DependencyManifest
{
    // Release: https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0
    public static PinnedInstaller VJoy { get; } = new(
        "vJoy",
        new Uri("https://github.com/BrunnerInnovation/vJoy/releases/download/v2.2.2.0/vJoySetup_v2.2.2.0_Win10_Win11.exe"),
        // Verified 2026-12-08: size matches, Authenticode valid (EV, signer "Brunner Elektronik AG").
        Sha256: "EF569A3105CD301B89580F18F60C66B339E95296ACF2C0DFCAF4B4BBF8AB68FE",
        ExpectedSize: 5302312,
        MinimumVersion: new Version(2, 1, 9),
        ManualPage: "https://github.com/BrunnerInnovation/vJoy/releases/tag/v2.2.2.0");

    // Release: https://github.com/nefarius/HidHide/releases/tag/v1.5.230.0
    public static PinnedInstaller HidHide { get; } = new(
        "HidHide",
        new Uri("https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe"),
        // Verified 2026-12-08: size matches, Authenticode valid (EV, signer "Nefarius Software Solutions e.U.").
        Sha256: "F4BBBCB82E6258641B887C74BC81C4C5F66E4AA811808DFC304347687B7605F6",
        ExpectedSize: 8078016,
        MinimumVersion: new Version(1, 5, 0),
        ManualPage: "https://github.com/nefarius/HidHide/releases/tag/v1.5.230.0");
}
