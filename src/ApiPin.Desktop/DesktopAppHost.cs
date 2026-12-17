using ApiPin.UI.Services;
using Microsoft.Web.WebView2.Core;
using Velopack;
using Velopack.Sources;

namespace ApiPin.Desktop;

/// <summary>
/// The desktop app's host info and updates. Updates come from GitHub Releases through Velopack, and only work
/// for a copy installed with Setup.exe (a zip or a dev build has nothing to update in place).
/// </summary>
internal sealed class DesktopAppHost : BasicAppHost
{
    public const string RepositoryUrl = "https://github.com/SilentVis/ApiPin";

    private readonly UpdateManager? _updates;
    private UpdateInfo? _downloaded;

    public DesktopAppHost()
    {
        try
        {
            var manager = new UpdateManager(new GithubSource(RepositoryUrl, null, false, null));
            if (manager.IsInstalled) _updates = manager;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or NotSupportedException)
        {
            // Not installed or locator unavailable: run without updates.
        }
    }

    /// <summary>Called just before restarting into an update, to save open tabs.</summary>
    public Action? BeforeRestart { get; set; }

    public override string HostName => _updates is null ? "Desktop" : "Desktop (installed)";

    public override string? WebViewVersion
    {
        get
        {
            try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or DllNotFoundException)
            {
                return null;
            }
        }
    }

    public override bool SupportsUpdates => _updates is not null;

    public override async Task<string?> CheckAndDownloadUpdateAsync(Action<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (_updates is null) return null;
        if (_downloaded is not null) return _downloaded.TargetFullRelease.Version.ToString();

        var update = await _updates.CheckForUpdatesAsync();
        if (update is null) return null;
        await _updates.DownloadUpdatesAsync(update, progress, cancellationToken);
        _downloaded = update;
        return update.TargetFullRelease.Version.ToString();
    }

    public override void RestartToUpdate()
    {
        if (_updates is null || _downloaded is null) return;
        BeforeRestart?.Invoke();
        _updates.ApplyUpdatesAndRestart(_downloaded.TargetFullRelease);
    }
}
