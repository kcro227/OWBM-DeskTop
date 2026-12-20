using Owbm.Core.Client;
using Owbm.Core.Logs;
using Owbm.Core.Settings;
using Owbm.Protocol;
using Xunit;

namespace Owbm.Core.Tests;

public class LiveWslE2ETests
{
    [Fact]
    public async Task LiveWsl_AutoLaunchHandshakeRestWsAndGracefulShutdown()
    {
        if (Environment.GetEnvironmentVariable("OWBM_RUN_LIVE_WSL_E2E") != "1")
            return;

        var ct = TestContext.Current.CancellationToken;
        var tempLogs = Path.Combine(AppContext.BaseDirectory, ".test-tmp", $"e2e-logs-{Guid.NewGuid():N}");
        var archive = new ClientLogArchive(tempLogs);
        await using var session = new OwbmConnectionSession(archive);

        var snapshotTcs = new TaskCompletionSource<SnapshotEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.ServerEventReceived += ev =>
        {
            if (ev is SnapshotEvent snap)
                snapshotTcs.TrySetResult(snap);
        };

        var liveToken = Environment.GetEnvironmentVariable("OWBM_LIVE_TOKEN");
        var isPrestarted = !string.IsNullOrWhiteSpace(liveToken);

        var profile = new ConnectionProfile
        {
            Id = "e2e-test",
            Name = "E2E Test WSL",
            Kind = isPrestarted ? ConnectionKind.RemoteLinux : ConnectionKind.LocalWsl,
            WslDistro = "openwrt",
            WorkspaceRoot = "/home/ikun/openwrt",
            Host = "127.0.0.1",
            Port = 27419,
            AutoStartWslDaemon = !isPrestarted,
            IdleTimeoutSeconds = 60,
            ProtectedToken = isPrestarted ? Owbm.Core.Security.SecretProtector.Protect(liveToken!) : null
        };

        try
        {
            await session.ConnectAsync(profile, ct: ct);
            Assert.NotNull(session.ServerHealth);
            Assert.Equal(ProtocolConstants.ProtocolVersion, session.ServerHealth.ProtocolVersion);
            Assert.True(session.ServerHealth.ManagedByClient);
            Assert.NotNull(session.Api);

            var snapshot = await snapshotTcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.NotNull(snapshot);

            var status = await session.Api.GetStatusAsync(ct);
            Assert.Equal("/home/ikun/openwrt", status.WorkspaceRoot);
            Assert.False(string.IsNullOrWhiteSpace(status.OwbmTarget));

            var sources = await session.Api.GetSourceTargetsAsync(ct);
            Assert.NotEmpty(sources.Items);

            var platforms = await session.Api.GetPlatformsAsync(ct: ct);
            Assert.True(platforms.TotalCount > 0);

            var stages = await session.Api.GetBuildStagesAsync(ct);
            Assert.True(stages.SourceExists);

            var metrics = await session.Api.GetHostMetricsAsync(ct);
            Assert.True(metrics.CpuCores >= 1);
            Assert.True(metrics.MemTotalMb > 0);

            var artifacts = await session.Api.GetArtifactsAsync(ct);
            Assert.NotNull(artifacts.Items);

            // Phase 2 read-only live checks on real ImmortalWrt workspace: Kconfig, Scripts/Pipelines, Packages
            var kc = await session.Api.OpenKconfigSessionAsync(forceReload: false, ct);
            Assert.True(kc.TotalItems > 100);
            Assert.NotEmpty(kc.RootMenus);
            var firstMenu = await session.Api.GetKconfigMenuAsync(kc.RootMenus[0].MenuId, ct);
            Assert.Equal(kc.RootMenus[0].MenuId, firstMenu.MenuId);
            var search = await session.Api.SearchKconfigAsync("TARGET", limit: 10, ct: ct);
            Assert.True(search.TotalMatches > 0);
            if (search.Items.Count > 0)
            {
                var detail = await session.Api.GetKconfigSymbolAsync(search.Items[0].Symbol, ct);
                Assert.Equal(search.Items[0].Symbol, detail.Item.Symbol);
            }

            var scripts = await session.Api.GetScriptsAsync(ct);
            Assert.NotNull(scripts.Scripts);
            var pipelines = await session.Api.GetPipelinesAsync(ct);
            Assert.NotNull(pipelines.Pipelines);
            var templates = await session.Api.GetPipelineTemplatesAsync(ct);
            Assert.NotEmpty(templates.Templates);

            var feeds = await session.Api.GetPackageFeedsAsync(ct);
            Assert.NotNull(feeds.Feeds);
            var pkgList = await session.Api.GetPackageListAsync(ct);
            Assert.NotNull(pkgList.Entries);
            var syncCheck = await session.Api.GetPackageSyncCheckAsync(ct);
            Assert.NotNull(syncCheck.Missing);
            var installed = await session.Api.GetInstalledPackagesAsync(ct);
            Assert.NotNull(installed.Items);

            // Phase 2 live interactive PTY WebSocket binary roundtrip
            var createdPty = await session.Api.CreatePtyAsync(new CreatePtyRequest("workspace", 100, 24), ct);
            await using (var pty = new PtyWebSocketSession(createdPty.PtyId, createdPty.Cwd, 100, 24))
            {
                await pty.ConnectAsync(profile.Host, profile.Port, session.CurrentToken!, ct);
                await pty.ResizeAsync(110, 28, ct);
                await pty.SendTextAsync("echo OWBM_LIVE_PTY_VERIFIED\r", ct);
                bool seen = false;
                for (int i = 0; i < 40; i++)
                {
                    if (pty.Emulator.GetVisiblePlainText().Contains("OWBM_LIVE_PTY_VERIFIED", StringComparison.Ordinal))
                    {
                        seen = true;
                        break;
                    }
                    await Task.Delay(100, ct);
                }
                Assert.True(seen, "Expected PTY WebSocket echo output inside Vt100Emulator buffer");
            }

            var shutdown = await session.Api.ShutdownDaemonAsync(new ShutdownRequest(ShutdownMode.Immediate), ct);
            Assert.True(shutdown.Scheduled);
        }
        finally
        {
            await session.DisconnectAsync();
            if (Directory.Exists(tempLogs))
                Directory.Delete(tempLogs, true);
        }
    }
}
