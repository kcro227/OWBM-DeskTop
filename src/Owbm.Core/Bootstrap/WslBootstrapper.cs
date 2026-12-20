using System.Diagnostics;
using System.Security.Principal;
using Owbm.Core.Platform;
using Owbm.Core.Security;
using Owbm.Core.Settings;
using Owbm.Protocol;

namespace Owbm.Core.Bootstrap;

public sealed record BootstrapResult(
    HealthResponse Health,
    string BearerToken,
    bool WasAutoStarted);

public sealed class WslBootstrapper
{
    public async Task<BootstrapResult> EnsureConnectedAsync(
        ConnectionProfile profile,
        IProgress<string>? statusProgress = null,
        CancellationToken ct = default)
    {
        using var probeHttp = new HttpClient { Timeout = TimeSpan.FromMilliseconds(900) };
        using var probeClient = new OwbmApiClient(profile.BaseUrl, null, probeHttp);

        HealthResponse? health = null;
        var wasAutoStarted = false;

        statusProgress?.Report($"正在检测服务端 {profile.BaseUrl} …");
        try
        {
            health = await probeClient.GetHealthAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            health = null;
        }

        if (health is null)
        {
            if (profile.Kind == ConnectionKind.LocalWsl && profile.AutoStartWslDaemon)
            {
                statusProgress?.Report($"服务端未运行，正在经 WSL ({profile.WslDistro}) 后台拉起 owbmd …");
                LaunchWslDaemonDetached(profile);
                wasAutoStarted = true;

                var deadline = DateTimeOffset.UtcNow.AddSeconds(12);
                var delayMs = 250;
                while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    try
                    {
                        health = await probeClient.GetHealthAsync(ct).ConfigureAwait(false);
                        break;
                    }
                    catch
                    {
                        delayMs = Math.Min(delayMs + 150, 800);
                    }
                }

                if (health is null)
                {
                    var bootLog = await TryReadWslBootLogAsync(profile, ct).ConfigureAwait(false);
                    var hint = BuildAccessDeniedHint(bootLog);
                    throw new InvalidOperationException(
                        $"已尝试在 WSL ({profile.WslDistro}) 启动 owbmd，但 12 秒内未能连上 {profile.BaseUrl}。" +
                        (string.IsNullOrWhiteSpace(hint) ? string.Empty : $"\n{hint}") +
                        (string.IsNullOrWhiteSpace(bootLog) ? string.Empty : $"\n启动日志：{bootLog}"));
                }
            }
            else
            {
                throw new InvalidOperationException(
                    $"无法连接到服务端 {profile.BaseUrl}，请确认 owbmd 已运行或 SSH 隧道已建立。");
            }
        }

        if (!ProtocolConstants.IsServerProtocolCompatible(health.ProtocolVersion))
        {
            throw new InvalidOperationException(
                $"协议版本不兼容：服务端协议为 v{health.ProtocolVersion}，客户端要求 v{ProtocolConstants.ExpectedMajorVersion}.x。");
        }

        string token;
        if (profile.Kind == ConnectionKind.LocalWsl)
        {
            statusProgress?.Report("正在自动读取本机 WSL 鉴权 Token …");
            token = await ReadWslTokenAsync(profile, health.WorkspaceHash, ct).ConfigureAwait(false);
        }
        else
        {
            token = SecretProtector.Unprotect(profile.ProtectedToken).Trim();
            if (string.IsNullOrWhiteSpace(token))
                throw new InvalidOperationException("远端 Linux 连接配置未设置 Bearer Token，请先在设置中填写。");
        }

        return new BootstrapResult(health, token, wasAutoStarted);
    }

    /// <summary>
    /// Spawn a hidden, non-awaited `wsl.exe` hosting `exec ./owbmd ...` in the foreground.
    /// Keeping `wsl.exe` alive until `owbmd` itself exits prevents WSL2 (when systemd is disabled)
    /// from auto-terminating the distro and killing backgrounded daemons during builds.
    /// </summary>
    private static void LaunchWslDaemonDetached(ConnectionProfile profile)
    {
        var rootQ = WslPathHelper.ShellQuoteSingle(profile.WorkspaceRoot);
        var hostQ = WslPathHelper.ShellQuoteSingle(profile.Host);
        var cmd =
            $"cd {rootQ} && " +
            $"exec ./owbmd --root {rootQ} --bind {hostQ} --port {profile.Port} " +
            $"--managed-by-client --idle-timeout {profile.IdleTimeoutSeconds} " +
            ">/tmp/owbmd-boot.log 2>&1 </dev/null";

        var psi = new ProcessStartInfo
        {
            FileName = "wsl.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            RedirectStandardInput = false
        };
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(profile.WslDistro);
        psi.ArgumentList.Add("--exec");
        psi.ArgumentList.Add("/bin/sh");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(cmd);

        var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 wsl.exe 拉起 owbmd");
        // Intentionally do not wait or kill; the process exits naturally when owbmd shuts down.
        proc.Dispose();
    }

    private static async Task<string> TryReadWslBootLogAsync(ConnectionProfile profile, CancellationToken ct)
    {
        try
        {
            var (_, stdout, _) = await RunWslCommandAsync(
                profile.WslDistro,
                "tail -n 20 /tmp/owbmd-boot.log 2>/dev/null || true",
                ct).ConfigureAwait(false);
            return stdout.Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static async Task<string> ReadWslTokenAsync(ConnectionProfile profile, string workspaceHash, CancellationToken ct)
    {
        var rootQ = WslPathHelper.ShellQuoteSingle(profile.WorkspaceRoot);
        var cmd = $"cd {rootQ} && p=$(./owbmd --root {rootQ} --print-token-path) && cat \"$p\"";
        var (exitCode, stdout, stderr) = await RunWslCommandAsync(profile.WslDistro, cmd, ct).ConfigureAwait(false);
        if (exitCode == 0)
        {
            var token = WslPathHelper.StripNuls(stdout).Trim();
            if (token.Length >= 16)
                return token;
        }

        // Fallback: try reading the token directly over \\wsl.localhost\<distro>\home\<user>\.config\owbm\tokens\<hash>.token
        if (!string.IsNullOrWhiteSpace(workspaceHash))
        {
            var uncHome = TryGuessWslTokenUncPath(profile.WslDistro, profile.WorkspaceRoot, workspaceHash);
            if (!string.IsNullOrEmpty(uncHome) && File.Exists(uncHome))
            {
                var token = (await File.ReadAllTextAsync(uncHome, ct).ConfigureAwait(false)).Trim();
                if (token.Length >= 16)
                    return token;
            }
        }

        var detail = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
        var hint = BuildAccessDeniedHint(detail);
        throw new InvalidOperationException(
            $"读取 WSL Token 失败（exit={exitCode}）：{detail}" +
            (string.IsNullOrWhiteSpace(hint) ? string.Empty : $"\n{hint}"));
    }

    private static string? TryGuessWslTokenUncPath(string distro, string workspaceRoot, string hash)
    {
        // e.g. /home/ikun/openwrt -> /home/ikun/.config/owbm/tokens/<hash>.token
        var parts = workspaceRoot.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0] == "home")
        {
            var linuxToken = $"/home/{parts[1]}/.config/owbm/tokens/{hash}.token";
            return WslPathHelper.ToWindowsUncPath(distro, linuxToken);
        }
        return null;
    }

    private static string BuildAccessDeniedHint(string detail)
    {
        if (!detail.Contains("E_ACCESSDENIED", StringComparison.OrdinalIgnoreCase) && !IsLowIntegrityProcess())
            return string.Empty;

        return "原因诊断：当前进程处于 Windows 低完整性级别（常见于所在文件夹被沙箱工具标记为 Low Mandatory Level），系统阻止了低完整性进程访问 WSL。" +
               "解决方法：① 双击发布目录中的「启动-owbm工作台.vbs」；② 将 owbm-desktop.exe 复制到桌面等普通目录运行；③ 或以管理员身份运行 icacls 恢复目录为 Medium 完整性级别。";
    }

    public static bool IsLowIntegrityProcess()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            if (id.Groups is null) return false;
            foreach (var g in id.Groups)
            {
                // S-1-16-4096 = Low Mandatory Level, S-1-16-0 = Untrusted
                if (g.Value is "S-1-16-4096" or "S-1-16-0")
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunWslCommandAsync(
        string distro,
        string shellCommand,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "wsl.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(distro);
        psi.ArgumentList.Add("--exec");
        psi.ArgumentList.Add("/bin/sh");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(shellCommand);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 wsl.exe");

        var outTask = ReadAllBytesAsync(proc.StandardOutput.BaseStream, ct);
        var errTask = ReadAllBytesAsync(proc.StandardError.BaseStream, ct);
        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        return (
            proc.ExitCode,
            WslPathHelper.DecodeWslBytes(await outTask.ConfigureAwait(false)),
            WslPathHelper.DecodeWslBytes(await errTask.ConfigureAwait(false))
        );
    }

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return ms.ToArray();
    }
}
