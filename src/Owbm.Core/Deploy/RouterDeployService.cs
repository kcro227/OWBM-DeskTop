using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Owbm.Core.Platform;
using Owbm.Core.Security;
using Owbm.Core.Settings;
using Owbm.Protocol;
using Renci.SshNet;

namespace Owbm.Core.Deploy;

public sealed record RouterPreflightReport(
    bool Connected,
    string BoardName,
    string ModelName,
    string OpenWrtRelease,
    string KernelInfo,
    long TmpFreeMb,
    long TmpTotalMb,
    bool HasBlockingWarning,
    IReadOnlyList<string> Warnings);

public sealed record DeployUploadResult(
    bool Success,
    string RemotePath,
    string ExpectedSha256,
    string RemoteSha256,
    string Message,
    string TransportUsed = "");

public sealed record SysupgradeOptions(
    bool KeepConfig = true,
    bool TestOnly = false,
    bool ForceFlash = false,
    bool WaitForRebootRecovery = true);

public sealed record SysupgradeResult(
    bool CommandSucceeded,
    bool RouterRecovered,
    string Output,
    string Message);

public sealed record DeployProgress(string Stage, double Percent, string Message);

/// <summary>
/// Direct Windows-to-Router SSH/SFTP deployment engine using SSH.NET + DPAPI.
/// Avoids WSL proxy fake-ip DNS interference by connecting directly to the LAN router IP.
/// </summary>
public sealed class RouterDeployService
{
    public async Task<RouterPreflightReport> PreflightAsync(
        RouterProfile router,
        ArtifactDto? artifact,
        CancellationToken ct = default)
    {
        return await Task.Run(() =>
        {
            using var ssh = CreateSshClient(router);
            ssh.Connect();
            ct.ThrowIfCancellationRequested();

            string boardJson = RunCommandOutput(ssh, "cat /etc/board.json 2>/dev/null || true");
            string releaseText = RunCommandOutput(ssh, "cat /etc/openwrt_release 2>/dev/null || true");
            string kernel = RunCommandOutput(ssh, "uname -sr 2>/dev/null || true").Trim();
            string dfOut = RunCommandOutput(ssh, $"df -k {WslPathHelper.ShellQuoteSingle(router.RemoteTmpDir)} 2>/dev/null || df -k /tmp");

            var (boardName, modelName) = ParseBoardJson(boardJson);
            var release = ParseOpenWrtRelease(releaseText);
            var (tmpFreeMb, tmpTotalMb) = ParseDfKilobytes(dfOut);
            var warnings = EvaluatePreflightWarnings(router, boardName, tmpFreeMb, artifact);

            ssh.Disconnect();
            return new RouterPreflightReport(
                Connected: true,
                BoardName: boardName,
                ModelName: modelName,
                OpenWrtRelease: release,
                KernelInfo: kernel,
                TmpFreeMb: tmpFreeMb,
                TmpTotalMb: tmpTotalMb,
                HasBlockingWarning: warnings.Count > 0,
                Warnings: warnings);
        }, ct).ConfigureAwait(false);
    }

    public async Task<DeployUploadResult> UploadAndVerifyAsync(
        RouterProfile router,
        ConnectionProfile workspaceProfile,
        OwbmApiClient api,
        ArtifactDto artifact,
        IProgress<DeployProgress>? progress = null,
        IProgress<string>? traceLog = null,
        CancellationToken ct = default)
    {
        string? tempFileToClean = null;
        try
        {
            // 1. Obtain local firmware stream (direct WSL UNC if accessible, otherwise HTTP stream from owbmd)
            string localPath;
            string expectedSha = artifact.Sha256;

            string? uncPath = workspaceProfile.Kind == ConnectionKind.LocalWsl
                ? WslPathHelper.ToWindowsUncPath(workspaceProfile.WslDistro, artifact.FullPath)
                : null;

            if (!string.IsNullOrEmpty(uncPath) && File.Exists(uncPath))
            {
                localPath = uncPath;
                progress?.Report(new DeployProgress("prepare", 15, $"直接使用本机 WSL 固件文件：{artifact.FileName}"));
            }
            else
            {
                tempFileToClean = Path.Combine(
                    AppSettings.GetDefaultDataDirectory(),
                    "tmp",
                    $"{Guid.NewGuid():N}-{artifact.FileName}");
                progress?.Report(new DeployProgress("download", 5, $"正在从构建机下载固件 {artifact.FileName} …"));
                var dlProgress = new Progress<(long Read, long? Total)>(p =>
                {
                    double pct = p.Total > 0 ? 5 + (p.Read * 35.0 / p.Total.Value) : 20;
                    progress?.Report(new DeployProgress("download", pct, $"从构建机拉取固件 {p.Read / 1024 / 1024.0:F1} MB …"));
                });
                var serverSha = await api.DownloadArtifactToFileAsync(artifact.Id, tempFileToClean, dlProgress, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(serverSha))
                    expectedSha = serverSha;
                localPath = tempFileToClean;
            }

            if (string.IsNullOrWhiteSpace(expectedSha))
            {
                await using var fs = File.OpenRead(localPath);
                var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
                expectedSha = Convert.ToHexStringLower(hash);
            }

            // 2. Upload to router /tmp/<filename> with automatic Dropbear-safe fallback (SFTP -> SCP -> SSH Stdin Pipe)
            string remoteDir = string.IsNullOrWhiteSpace(router.RemoteTmpDir) ? "/tmp" : router.RemoteTmpDir.TrimEnd('/');
            string remotePath = $"{remoteDir}/{artifact.FileName}";
            long totalSize = new FileInfo(localPath).Length;

            var sw = Stopwatch.StartNew();
            string transportUsed = await UploadFileWithFallbackAsync(
                router,
                localPath,
                remotePath,
                totalSize,
                progress,
                traceLog,
                ct).ConfigureAwait(false);
            sw.Stop();

            double speedMbps = sw.Elapsed.TotalSeconds > 0.05
                ? (totalSize / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds
                : 0;
            traceLog?.Report(speedMbps > 0
                ? $"✓ 通过 {transportUsed} 上传完成（{totalSize / 1024.0 / 1024.0:F2} MB，耗时 {sw.Elapsed.TotalSeconds:F1}s，约 {speedMbps:F1} MB/s）"
                : $"✓ 通过 {transportUsed} 上传完成（{totalSize / 1024.0 / 1024.0:F2} MB）");

            // 3. Strict remote sha256sum check (auto-delete remote file on mismatch!)
            progress?.Report(new DeployProgress("verify", 90, "正在路由器端校验 SHA256 …"));
            string remoteSha = await Task.Run(() =>
            {
                using var ssh = CreateSshClient(router);
                ssh.Connect();
                string quoted = WslPathHelper.ShellQuoteSingle(remotePath);
                string raw = RunCommandOutput(ssh, $"sha256sum {quoted}").Trim();
                string parsedSha = raw.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;

                if (!string.Equals(parsedSha, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    // Security safeguard: immediately remove corrupted firmware from router /tmp
                    RunCommandOutput(ssh, $"rm -f {quoted}");
                }
                ssh.Disconnect();
                return parsedSha;
            }, ct).ConfigureAwait(false);

            bool matched = string.Equals(remoteSha, expectedSha, StringComparison.OrdinalIgnoreCase);
            progress?.Report(new DeployProgress(
                "verify",
                100,
                matched ? $"[{transportUsed}] SHA256 严格一致，固件已安全就绪。" : "SHA256 校验失败，已自动删除远端损坏文件！"));

            return new DeployUploadResult(
                Success: matched,
                RemotePath: remotePath,
                ExpectedSha256: expectedSha,
                RemoteSha256: remoteSha,
                Message: matched
                    ? $"已通过 {transportUsed} 上传至 {remotePath} 且 SHA256 完全一致 ({remoteSha[..Math.Min(12, remoteSha.Length)]}…)"
                    : $"SHA256 不一致！期望 {expectedSha}，远端实测 {remoteSha}；已自动删除远端文件。",
                TransportUsed: transportUsed);
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempFileToClean) && File.Exists(tempFileToClean))
            {
                try { File.Delete(tempFileToClean); } catch { }
            }
        }
    }

    private static async Task<string> UploadFileWithFallbackAsync(
        RouterProfile router,
        string localPath,
        string remotePath,
        long totalSize,
        IProgress<DeployProgress>? progress,
        IProgress<string>? traceLog,
        CancellationToken ct)
    {
        return router.UploadMode switch
        {
            RouterUploadMode.Sftp => await RunSftpUploadAsync(router, localPath, remotePath, totalSize, progress, ct).ConfigureAwait(false),
            RouterUploadMode.Scp => await RunScpUploadAsync(router, localPath, remotePath, totalSize, progress, ct).ConfigureAwait(false),
            RouterUploadMode.SshPipe => await RunSshPipeUploadAsync(router, localPath, remotePath, totalSize, progress, ct).ConfigureAwait(false),
            _ => await RunAutoFallbackUploadAsync(router, localPath, remotePath, totalSize, progress, traceLog, ct).ConfigureAwait(false)
        };
    }

    private static async Task<string> RunAutoFallbackUploadAsync(
        RouterProfile router,
        string localPath,
        string remotePath,
        long totalSize,
        IProgress<DeployProgress>? progress,
        IProgress<string>? traceLog,
        CancellationToken ct)
    {
        // Tier 1: SFTP (fast when openssh-sftp-server is installed)
        try
        {
            return await RunSftpUploadAsync(router, localPath, remotePath, totalSize, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception sftpEx)
        {
            traceLog?.Report($"⚠ SFTP 不可用（{sftpEx.Message}，OpenWrt/Dropbear 默认未装 sftp-server），自动回退至 SCP…");
        }

        // Tier 2: SCP (built into stock OpenWrt Dropbear)
        try
        {
            return await RunScpUploadAsync(router, localPath, remotePath, totalSize, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception scpEx)
        {
            traceLog?.Report($"⚠ SCP 不可用（{scpEx.Message}），自动回退至通用 SSH 管道 (cat)…");
        }

        // Tier 3: Universal SSH Exec Stdin Pipe (works on 100% of OpenWrt/Dropbear/OpenSSH routers)
        return await RunSshPipeUploadAsync(router, localPath, remotePath, totalSize, progress, ct).ConfigureAwait(false);
    }

    private static Task<string> RunSftpUploadAsync(
        RouterProfile router,
        string localPath,
        string remotePath,
        long totalSize,
        IProgress<DeployProgress>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            progress?.Report(new DeployProgress("upload", 40, $"正在通过 SFTP 上传至 {router.Host}:{remotePath} …"));
            using var sftp = CreateSftpClient(router);
            sftp.OperationTimeout = TimeSpan.FromMinutes(3);
            sftp.Connect();
            ct.ThrowIfCancellationRequested();

            long lastReportMs = 0;
            var sw = Stopwatch.StartNew();
            using var fileStream = File.OpenRead(localPath);
            sftp.UploadFile(fileStream, remotePath, canOverride: true, uploaded =>
            {
                ct.ThrowIfCancellationRequested();
                long nowMs = sw.ElapsedMilliseconds;
                if (nowMs - lastReportMs >= 120 || (long)uploaded >= totalSize)
                {
                    lastReportMs = nowMs;
                    double pct = totalSize > 0 ? 40 + (uploaded * 48.0 / totalSize) : 65;
                    progress?.Report(new DeployProgress("upload", pct, $"[SFTP] 上传中：{uploaded / 1024.0 / 1024.0:F1} / {totalSize / 1024.0 / 1024.0:F1} MB"));
                }
            });
            sftp.Disconnect();
            return "SFTP";
        }, ct);
    }

    private static Task<string> RunScpUploadAsync(
        RouterProfile router,
        string localPath,
        string remotePath,
        long totalSize,
        IProgress<DeployProgress>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            progress?.Report(new DeployProgress("upload", 40, $"正在通过 SCP 上传至 {router.Host}:{remotePath} …"));
            using var scp = CreateScpClient(router);
            scp.BufferSize = 65536;
            scp.OperationTimeout = TimeSpan.FromMinutes(3);
            scp.Connect();
            ct.ThrowIfCancellationRequested();

            long lastReportMs = 0;
            var sw = Stopwatch.StartNew();
            scp.Uploading += (_, e) =>
            {
                long nowMs = sw.ElapsedMilliseconds;
                if (nowMs - lastReportMs >= 120 || e.Uploaded >= e.Size)
                {
                    lastReportMs = nowMs;
                    long denom = e.Size > 0 ? e.Size : totalSize;
                    double pct = denom > 0 ? 40 + (e.Uploaded * 48.0 / denom) : 65;
                    progress?.Report(new DeployProgress("upload", pct, $"[SCP] 上传中：{e.Uploaded / 1024.0 / 1024.0:F1} / {denom / 1024.0 / 1024.0:F1} MB"));
                }
            };

            scp.Upload(new FileInfo(localPath), remotePath);
            scp.Disconnect();
            return "SCP";
        }, ct);
    }

    private static Task<string> RunSshPipeUploadAsync(
        RouterProfile router,
        string localPath,
        string remotePath,
        long totalSize,
        IProgress<DeployProgress>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            progress?.Report(new DeployProgress("upload", 40, $"正在通过 SSH 管道 (cat) 上传至 {router.Host}:{remotePath} …"));
            using var ssh = CreateSshClient(router);
            ssh.Connect();
            ct.ThrowIfCancellationRequested();

            string quoted = WslPathHelper.ShellQuoteSingle(remotePath);
            using var cmd = ssh.CreateCommand($"cat > {quoted}");
            cmd.CommandTimeout = TimeSpan.FromMinutes(5);
            var asyncResult = cmd.BeginExecute();

            try
            {
                using (var stdin = cmd.CreateInputStream())
                using (var fileStream = File.OpenRead(localPath))
                {
                    var buffer = new byte[65536];
                    long uploaded = 0;
                    long lastReportMs = 0;
                    var sw = Stopwatch.StartNew();

                    int read;
                    while ((read = fileStream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        stdin.Write(buffer, 0, read);
                        uploaded += read;

                        long nowMs = sw.ElapsedMilliseconds;
                        if (nowMs - lastReportMs >= 120 || uploaded >= totalSize)
                        {
                            lastReportMs = nowMs;
                            double pct = totalSize > 0 ? 40 + (uploaded * 48.0 / totalSize) : 65;
                            progress?.Report(new DeployProgress("upload", pct, $"[SSH 管道] 上传中：{uploaded / 1024.0 / 1024.0:F1} / {totalSize / 1024.0 / 1024.0:F1} MB"));
                        }
                    }
                    stdin.Flush();
                }

                cmd.EndExecute(asyncResult);
                if (cmd.ExitStatus != 0)
                {
                    string err = string.IsNullOrWhiteSpace(cmd.Error) ? $"exit code {cmd.ExitStatus}" : cmd.Error.Trim();
                    throw new IOException($"远端 cat 写入失败：{err}");
                }
            }
            catch
            {
                // Best-effort cleanup of partial file on failure/cancel
                try { RunCommandOutput(ssh, $"rm -f {quoted}"); } catch { }
                throw;
            }
            finally
            {
                try { ssh.Disconnect(); } catch { }
            }

            return "SSH 管道";
        }, ct);
    }

    public async Task<SysupgradeResult> ExecuteSysupgradeAsync(
        RouterProfile router,
        string remoteFirmwarePath,
        SysupgradeOptions options,
        IProgress<string>? outputLog = null,
        CancellationToken ct = default)
    {
        string cmdText = BuildSysupgradeCommand(remoteFirmwarePath, options);
        outputLog?.Report($">>> 执行路由器命令：{cmdText}");

        string combinedOutput = string.Empty;
        bool succeeded;

        try
        {
            (succeeded, combinedOutput) = await Task.Run(() =>
            {
                using var ssh = CreateSshClient(router);
                ssh.Connect();
                using var cmd = ssh.CreateCommand(cmdText);
                cmd.CommandTimeout = TimeSpan.FromMinutes(3);
                string stdout = cmd.Execute();
                string stderr = cmd.Error;
                string all = string.Join(Environment.NewLine, new[] { stdout, stderr }.Where(s => !string.IsNullOrWhiteSpace(s)));
                bool ok = cmd.ExitStatus == 0;
                try { ssh.Disconnect(); } catch { }
                return (ok, all);
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!options.TestOnly)
        {
            // During real sysupgrade, the router kills dropbear/sshd as it reboots — this is expected!
            combinedOutput = $"SSH 会话随路由器重启断开（预期行为）：{ex.Message}";
            succeeded = true;
        }

        if (!string.IsNullOrWhiteSpace(combinedOutput))
            outputLog?.Report(combinedOutput);

        if (options.TestOnly)
        {
            return new SysupgradeResult(
                CommandSucceeded: succeeded,
                RouterRecovered: true,
                Output: combinedOutput,
                Message: succeeded
                    ? "sysupgrade -T 干跑测试通过！固件格式与校验有效，未实际刷写。"
                    : "sysupgrade -T 干跑验证未通过，请检查下方输出。");
        }

        if (!succeeded)
        {
            return new SysupgradeResult(
                CommandSucceeded: false,
                RouterRecovered: false,
                Output: combinedOutput,
                Message: "sysupgrade 命令返回失败，已中止等待重启。");
        }

        if (!options.WaitForRebootRecovery)
        {
            return new SysupgradeResult(true, false, combinedOutput, "已下发 sysupgrade 刷机命令。");
        }

        outputLog?.Report(">>> 正在等待路由器刷写并重启恢复（等待 15s 后开始探活 SSH 端口）…");
        bool recovered = await WaitForRouterRecoveryAsync(router.Host, router.Port, outputLog, ct).ConfigureAwait(false);
        return new SysupgradeResult(
            CommandSucceeded: true,
            RouterRecovered: recovered,
            Output: combinedOutput,
            Message: recovered
                ? $"路由器 {router.Host} 刷机后已重新上线！"
                : $"等待 180 秒后仍未探测到 {router.Host}:{router.Port}，请人工检查路由器指示灯或 IP 变更。");
    }

    public static string BuildSysupgradeCommand(string remoteFirmwarePath, SysupgradeOptions options)
    {
        var flags = new List<string>();
        if (options.TestOnly)
        {
            flags.Add("-T");
        }
        else
        {
            if (!options.KeepConfig) flags.Add("-n");
            if (options.ForceFlash) flags.Add("-F");
        }
        string flagPart = flags.Count > 0 ? " " + string.Join(" ", flags) : string.Empty;
        return $"sysupgrade{flagPart} {WslPathHelper.ShellQuoteSingle(remoteFirmwarePath)}";
    }

    public static (string BoardName, string ModelName) ParseBoardJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return ("unknown", "未知设备");
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("model", out var model))
            {
                string id = model.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "unknown" : "unknown";
                string name = model.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? id : id;
                return (id, name);
            }
        }
        catch { }
        return ("unknown", "未知设备");
    }

    public static string ParseOpenWrtRelease(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "未知版本";
        string? desc = null;
        string? target = null;
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("DISTRIB_DESCRIPTION="))
                desc = t["DISTRIB_DESCRIPTION=".Length..].Trim('\'', '"');
            else if (t.StartsWith("DISTRIB_TARGET="))
                target = t["DISTRIB_TARGET=".Length..].Trim('\'', '"');
        }
        return (desc, target) switch
        {
            (not null, not null) => $"{desc} ({target})",
            (not null, null) => desc,
            (null, not null) => target,
            _ => "未知版本"
        };
    }

    public static (long FreeMb, long TotalMb) ParseDfKilobytes(string dfOutput)
    {
        if (string.IsNullOrWhiteSpace(dfOutput))
            return (0, 0);
        var lines = dfOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            var cols = Regex.Split(lines[i].Trim(), @"\s+");
            if (cols.Length >= 4 && long.TryParse(cols[1], out var totalKb) && long.TryParse(cols[3], out var availKb))
            {
                return (availKb / 1024, totalKb / 1024);
            }
        }
        return (0, 0);
    }

    public static List<string> EvaluatePreflightWarnings(
        RouterProfile router,
        string boardName,
        long tmpFreeMb,
        ArtifactDto? artifact)
    {
        var warnings = new List<string>();

        if (!string.IsNullOrWhiteSpace(router.ExpectedBoardPattern)
            && !boardName.Contains(router.ExpectedBoardPattern.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"路由器实际板型 '{boardName}' 与预期标识 '{router.ExpectedBoardPattern}' 不符！");
        }

        if (artifact is not null)
        {
            long requiredMb = (long)Math.Ceiling((artifact.SizeBytes * 1.5) / (1024.0 * 1024.0));
            if (tmpFreeMb > 0 && tmpFreeMb < requiredMb)
            {
                warnings.Add($"路由器 {router.RemoteTmpDir} 剩余空间不足（剩余 {tmpFreeMb} MB，建议至少 {requiredMb} MB，即固件大小的 1.5 倍）！");
            }

            if (!string.IsNullOrWhiteSpace(boardName) && boardName != "unknown")
            {
                // Normalize 'netcore,n60-pro' -> tokens ['netcore', 'n60-pro'] / 'netcore_n60-pro'
                string normBoard = boardName.Replace(',', '_').ToLowerInvariant();
                string shortModel = boardName.Contains(',') ? boardName[(boardName.IndexOf(',') + 1)..].ToLowerInvariant() : normBoard;
                string fwLower = artifact.FileName.ToLowerInvariant();
                if (!fwLower.Contains(normBoard) && !fwLower.Contains(shortModel) && !fwLower.Contains("x86-64"))
                {
                    warnings.Add($"固件文件名 '{artifact.FileName}' 中未包含当前路由器板型标识 '{boardName}'，请务必核对是否为同机型固件！");
                }
            }
        }

        return warnings;
    }

    private static async Task<bool> WaitForRouterRecoveryAsync(
        string host,
        int port,
        IProgress<string>? outputLog,
        CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
        var deadline = DateTimeOffset.UtcNow.AddSeconds(180);
        int attempt = 0;

        while (DateTimeOffset.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            attempt++;
            try
            {
                using var tcp = new TcpClient();
                using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                probeCts.CancelAfter(TimeSpan.FromSeconds(2));
                await tcp.ConnectAsync(host, port, probeCts.Token).ConfigureAwait(false);
                if (tcp.Connected)
                {
                    outputLog?.Report($">>> 探活成功！{host}:{port} 已重新上线。");
                    return true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                if (attempt % 4 == 0)
                    outputLog?.Report($">>> 仍在等待 {host}:{port} 重启恢复…");
            }
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        return false;
    }

    private static ConnectionInfo BuildConnectionInfo(RouterProfile router)
    {
        string secret = SecretProtector.Unprotect(router.ProtectedSecret);
        AuthenticationMethod auth = router.AuthType == RouterAuthType.PrivateKey
            ? CreatePrivateKeyAuth(router, secret)
            : new PasswordAuthenticationMethod(router.Username, secret);

        return new ConnectionInfo(router.Host, router.Port, router.Username, auth)
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
    }

    private static PrivateKeyAuthenticationMethod CreatePrivateKeyAuth(RouterProfile router, string passphrase)
    {
        if (string.IsNullOrWhiteSpace(router.PrivateKeyPath) || !File.Exists(router.PrivateKeyPath))
            throw new FileNotFoundException($"SSH 私钥文件不存在：{router.PrivateKeyPath}");

        var key = string.IsNullOrEmpty(passphrase)
            ? new PrivateKeyFile(router.PrivateKeyPath)
            : new PrivateKeyFile(router.PrivateKeyPath, passphrase);
        return new PrivateKeyAuthenticationMethod(router.Username, key);
    }

    private static SshClient CreateSshClient(RouterProfile router) => new(BuildConnectionInfo(router));
    private static SftpClient CreateSftpClient(RouterProfile router) => new(BuildConnectionInfo(router));
    private static ScpClient CreateScpClient(RouterProfile router) => new(BuildConnectionInfo(router), RemotePathTransformation.ShellQuote);

    private static string RunCommandOutput(SshClient ssh, string command)
    {
        using var cmd = ssh.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(15);
        return cmd.Execute();
    }
}
