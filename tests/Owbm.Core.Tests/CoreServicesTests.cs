using System.Text;
using Owbm.Core.Deploy;
using Owbm.Core.Logs;
using Owbm.Core.Platform;
using Owbm.Core.Security;
using Owbm.Core.Settings;
using Owbm.Core.Terminal;
using Owbm.Protocol;
using Xunit;

namespace Owbm.Core.Tests;

public class CoreServicesTests
{
    [Fact]
    public void SecretProtector_RoundTripsWithDpapi()
    {
        const string secret = "my-router-password-!@#";
        var cipher = SecretProtector.Protect(secret);
        Assert.NotEqual(secret, cipher);
        if (OperatingSystem.IsWindows())
            Assert.StartsWith("dpapi:", cipher);
        Assert.Equal(secret, SecretProtector.Unprotect(cipher));
    }

    [Fact]
    public void WslPathHelper_ConvertsUncWindowsPathsAndCreatesZip()
    {
        var unc = WslPathHelper.ToWindowsUncPath("openwrt", "/home/ikun/openwrt/srcs/immortal/bin");
        Assert.Equal(@"\\wsl.localhost\openwrt\home\ikun\openwrt\srcs\immortal\bin", unc);
        Assert.Equal("hello", WslPathHelper.StripNuls("h\0e\0l\0l\0o\0"));

        Assert.True(WslPathHelper.TryWindowsToWslPath(@"B:\backup\owbm-export", "openwrt", out var bPath));
        Assert.Equal("/mnt/b/backup/owbm-export", bPath);
        Assert.True(WslPathHelper.TryWindowsToWslPath(@"\\wsl.localhost\openwrt\home\ikun\openwrt\backup", "openwrt", out var wslPath));
        Assert.Equal("/home/ikun/openwrt/backup", wslPath);
        Assert.False(WslPathHelper.TryWindowsToWslPath(@"\\nas.lan\NVME\owbm", "openwrt", out _));
        Assert.True(WslPathHelper.TryWindowsToWslPath("backup/owbm-export", "openwrt", out var relPath));
        Assert.Equal("backup/owbm-export", relPath);

        var tempDir = Path.Combine(AppContext.BaseDirectory, ".test-tmp", $"owbm-zip-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(Path.Combine(tempDir, "targets", "demo"));
            File.WriteAllText(Path.Combine(tempDir, "manifest.json"), "{\"version\":1}");
            File.WriteAllText(Path.Combine(tempDir, "targets", "demo", "source.json"), "{}");
            var bytes = WslPathHelper.CreateZipBytesFromDirectory(tempDir);
            Assert.True(bytes.Length > 30);
            Assert.Equal((byte)'P', bytes[0]);
            Assert.Equal((byte)'K', bytes[1]);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SettingsBackupService_ExportsRedactsPreviewsAndMerges()
    {
        var tempDir = Path.Combine(AppContext.BaseDirectory, ".test-tmp", $"owbm-setbak-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            var storePath = Path.Combine(tempDir, "live-settings.json");
            var exportPath = Path.Combine(tempDir, "exported-settings.json");

            var store = new SettingsStore(storePath);
            var live = store.Load();
            live.Profiles[0].ProtectedToken = "dpapi:secret-token";
            live.Routers[0].ProtectedSecret = "dpapi:secret-pass";
            live.Theme = ThemePreference.Light;
            store.Save(live);

            // Default export strips DPAPI secrets
            SettingsBackupService.ExportToFile(live, exportPath, includeSecrets: false);
            var prev = SettingsBackupService.PreviewFile(exportPath);
            Assert.Equal(1, prev.ProfileCount);
            Assert.Equal(1, prev.RouterCount);
            Assert.False(prev.ContainsEncryptedSecrets);
            Assert.Equal(ThemePreference.Light, prev.Theme);

            // Add a second profile in exported file and merge into fresh store
            var store2 = new SettingsStore(Path.Combine(tempDir, "target-settings.json"));
            var dst = store2.Load();
            dst.Profiles[0].Id = "local-only";
            dst.Profiles[0].WorkspaceRoot = "/home/other/openwrt";
            dst.Routers[0].Host = "192.168.99.1";
            store2.Save(dst);

            var outcome = SettingsBackupService.ImportFromFile(store2, dst, exportPath, SettingsImportMode.MergeProfilesAndRouters);
            Assert.Equal(1, outcome.ProfilesImported);
            Assert.Equal(1, outcome.RoutersImported);
            Assert.Equal(2, outcome.Settings.Profiles.Count);
            Assert.Equal(2, outcome.Settings.Routers.Count);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void ClientLogArchive_AppendsDedupesAndFiltersLocally()
    {
        var temp = Path.Combine(AppContext.BaseDirectory, ".test-tmp", $"owbm-log-test-{Guid.NewGuid():N}");
        try
        {
            var archive = new ClientLogArchive(temp);
            var task = new TaskSummary(
                "run-1", "compile", "编译固件", "running",
                1000, 0, 0, null, false, false, 0, 0, false, "immortal", "x86/64");
            archive.EnsureRunStarted("p1", task);

            var seq1 = archive.AppendEntries("p1", "run-1", [
                new LogEntryDto(1, 100, LogStreamDto.Stdout, LogLevelDto.Info, "Compiling foo.c"),
                new LogEntryDto(2, 101, LogStreamDto.Stderr, LogLevelDto.Warn, "warning: unused variable"),
                new LogEntryDto(3, 102, LogStreamDto.Stderr, LogLevelDto.Error, "error: missing header")
            ]);
            Assert.Equal(3UL, seq1);

            // Replaying overlapping seq should not duplicate lines
            var seq2 = archive.AppendEntries("p1", "run-1", [
                new LogEntryDto(2, 101, LogStreamDto.Stderr, LogLevelDto.Warn, "warning: unused variable"),
                new LogEntryDto(4, 103, LogStreamDto.Stdout, LogLevelDto.Info, "Done.")
            ]);
            Assert.Equal(4UL, seq2);

            var runs = archive.ListRuns("p1");
            Assert.Single(runs);
            Assert.Equal(1, runs[0].ErrorCount);
            Assert.Equal(1, runs[0].WarnCount);

            var allLines = archive.ReadLogLines(runs[0].LogFilePath);
            Assert.Equal(4, allLines.Count);

            var onlyErrors = archive.ReadLogLines(runs[0].LogFilePath, levelFilter: "error");
            Assert.Single(onlyErrors);
            Assert.Contains("missing header", onlyErrors[0]);

            Assert.True(archive.DeleteArchivedRun("p1", "run-1"));
            Assert.Empty(archive.ListRuns("p1"));
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
    }

    [Fact]
    public void SettingsStore_CreatesAndPersistsDefaults()
    {
        var tempFile = Path.Combine(AppContext.BaseDirectory, ".test-tmp", $"owbm-settings-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempFile);
            var loaded = store.Load();
            Assert.Single(loaded.Profiles);
            Assert.Equal("openwrt", loaded.GetActiveProfile().WslDistro);

            loaded.CloseBehavior = CloseBehavior.ExitFinishBuildThenShutdown;
            loaded.IsPrimarySideBarOpen = false;
            loaded.KconfigTreeWidth = 312;
            loaded.KconfigInspectorWidth = 9999; // should clamp to 620
            loaded.DeployProfileWidth = 100;     // should clamp to 220
            loaded.Routers[0].UploadMode = RouterUploadMode.SshPipe;
            store.Save(loaded);

            var reloaded = store.Load();
            Assert.Equal(CloseBehavior.ExitFinishBuildThenShutdown, reloaded.CloseBehavior);
            Assert.False(reloaded.IsPrimarySideBarOpen);
            Assert.Equal(312, reloaded.KconfigTreeWidth);
            Assert.Equal(620, reloaded.KconfigInspectorWidth);
            Assert.Equal(220, reloaded.DeployProfileWidth);
            Assert.Equal(RouterUploadMode.SshPipe, reloaded.Routers[0].UploadMode);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void Vt100Emulator_HandlesColorsAltScreenAndSplitUtf8()
    {
        var emu = new Vt100Emulator(40, 10);
        // Split a 3-byte UTF-8 Chinese character '中' across two binary chunks
        var utf8 = Encoding.UTF8.GetBytes("\x1b[32mHello 中\x1b[0m\r\nLine2");
        emu.Feed(utf8.AsSpan(0, 12));
        emu.Feed(utf8.AsSpan(12));

        var snap = emu.CaptureSnapshot();
        Assert.Equal('H', snap.Grid[0, 0].Char);
        Assert.Equal(0x98C379u, snap.Grid[0, 0].FgRgb);
        Assert.Contains("Hello 中", emu.GetVisiblePlainText());
        Assert.Contains("Line2", emu.GetVisiblePlainText());

        // Enter alt screen (?1049h), draw TUI text, then leave (?1049l) -> main screen restored
        emu.FeedText("\x1b[?1049h\x1b[2;3HMENUCONFIG\x1b[?1049l");
        var restored = emu.GetVisiblePlainText();
        Assert.Contains("Hello 中", restored);
        Assert.DoesNotContain("MENUCONFIG", restored);
    }

    [Fact]
    public void RouterDeployService_PreflightWarningsAndSysupgradeCommands()
    {
        var (board, model) = RouterDeployService.ParseBoardJson("""
            {"model":{"id":"netcore,n60-pro","name":"Netcore N60 Pro"}}
            """);
        Assert.Equal("netcore,n60-pro", board);
        Assert.Equal("Netcore N60 Pro", model);

        var (freeMb, totalMb) = RouterDeployService.ParseDfKilobytes("""
            Filesystem           1K-blocks      Used Available Use% Mounted on
            tmpfs                   256000      2048    253952   1% /tmp
            """);
        Assert.Equal(248, freeMb);
        Assert.Equal(250, totalMb);

        var router = new RouterProfile { ExpectedBoardPattern = "netcore,n60-pro", RemoteTmpDir = "/tmp" };
        var goodFw = new ArtifactDto("1", "immortalwrt-mediatek-filogic-netcore_n60-pro-squashfs-sysupgrade.itb", "/tmp/a", 25 * 1024 * 1024, 0, "abc", "immortal", "mediatek/filogic");
        Assert.Empty(RouterDeployService.EvaluatePreflightWarnings(router, board, 248, goodFw));

        var wrongFw = new ArtifactDto("2", "immortalwrt-x86-generic-combined.img.gz", "/tmp/b", 300 * 1024 * 1024, 0, "def", "immortal", "x86/64");
        var warnings = RouterDeployService.EvaluatePreflightWarnings(router, board, 100, wrongFw);
        Assert.Equal(2, warnings.Count); // both low space and board mismatch!

        Assert.Equal("sysupgrade -T '/tmp/fw.bin'", RouterDeployService.BuildSysupgradeCommand("/tmp/fw.bin", new SysupgradeOptions(TestOnly: true)));
        Assert.Equal("sysupgrade '/tmp/fw.bin'", RouterDeployService.BuildSysupgradeCommand("/tmp/fw.bin", new SysupgradeOptions(KeepConfig: true)));
        Assert.Equal("sysupgrade -n '/tmp/fw.bin'", RouterDeployService.BuildSysupgradeCommand("/tmp/fw.bin", new SysupgradeOptions(KeepConfig: false)));
        Assert.Equal("sysupgrade -n -F '/tmp/fw.bin'", RouterDeployService.BuildSysupgradeCommand("/tmp/fw.bin", new SysupgradeOptions(KeepConfig: false, ForceFlash: true)));
    }

    [Fact]
    public void SettingsStore_DefaultsToProgramConfigDirAndSupportsCustomRelocation()
    {
        var customDir = Path.Combine(AppContext.BaseDirectory, ".test-tmp", $"owbm-custom-cfg-{Guid.NewGuid():N}");
        var prevEnv = Environment.GetEnvironmentVariable("OWBM_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("OWBM_DATA_DIR", null);
            AppSettings.SaveCustomDataDirectoryPointer(null);
            AppSettings.ResetResolvedDataDirectoryCache();

            // Default must resolve inside program install directory `config`
            var expectedDefault = AppSettings.GetProgramConfigDirectory();
            Assert.Equal(expectedDefault, AppSettings.GetDefaultDataDirectory(), ignoreCase: true);

            // Relocate to custom directory and verify pointer + file persistence
            var store = new SettingsStore();
            var cfg = store.Load();
            store.RelocateDataDirectory(customDir, persistPointer: true);
            cfg.Theme = ThemePreference.Light;
            store.Save(cfg);

            Assert.Equal(Path.GetFullPath(customDir), store.DataDirectory, ignoreCase: true);
            Assert.True(File.Exists(Path.Combine(customDir, "settings.json")));
            Assert.Equal(Path.GetFullPath(customDir), AppSettings.ReadCustomDataDirectoryPointer(), ignoreCase: true);

            // Fresh resolution picks up the custom pointer
            AppSettings.ResetResolvedDataDirectoryCache();
            Assert.Equal(Path.GetFullPath(customDir), AppSettings.GetDefaultDataDirectory(), ignoreCase: true);

            // Resetting back to default clears pointer cleanly
            store.RelocateDataDirectory(expectedDefault, persistPointer: true);
            Assert.Null(AppSettings.ReadCustomDataDirectoryPointer());
        }
        finally
        {
            AppSettings.SaveCustomDataDirectoryPointer(null);
            AppSettings.ResetResolvedDataDirectoryCache();
            Environment.SetEnvironmentVariable("OWBM_DATA_DIR", prevEnv);
            if (Directory.Exists(customDir)) Directory.Delete(customDir, true);
            var testCfgDir = AppSettings.GetProgramConfigDirectory();
            if (Directory.Exists(testCfgDir))
            {
                try { Directory.Delete(testCfgDir, true); } catch { }
            }
        }
    }
}
