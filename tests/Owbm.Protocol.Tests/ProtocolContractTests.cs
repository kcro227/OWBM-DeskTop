using System.Text.Json;
using Owbm.Protocol;
using Xunit;

namespace Owbm.Protocol.Tests;

public class ProtocolContractTests
{
    [Fact]
    public void ProtocolVersionCompatibility_ChecksMajor()
    {
        Assert.True(ProtocolConstants.IsServerProtocolCompatible("1.0.0"));
        Assert.True(ProtocolConstants.IsServerProtocolCompatible("1.4.2"));
        Assert.False(ProtocolConstants.IsServerProtocolCompatible("2.0.0"));
        Assert.False(ProtocolConstants.IsServerProtocolCompatible(""));
    }

    [Fact]
    public void DeserializesRustSnakeCaseHealthAndEvents()
    {
        const string healthJson = """
        {
          "server_version": "0.2.0",
          "protocol_version": "1.0.0",
          "min_client_version": "0.2.0",
          "workspace_root": "/home/ikun/openwrt",
          "workspace_hash": "0123456789abcdef",
          "managed_by_client": true,
          "pid": 1234,
          "uptime_secs": 42,
          "active_task": null,
          "external_lock": null,
          "unacked_log_count": 2
        }
        """;

        var health = JsonSerializer.Deserialize<HealthResponse>(healthJson, OwbmJson.Options);
        Assert.NotNull(health);
        Assert.Equal("1.0.0", health.ProtocolVersion);
        Assert.True(health.ManagedByClient);
        Assert.Equal(2, health.UnackedLogCount);

        const string logBatchEvent = """
        {
          "type": "task_log_batch",
          "run_id": "20261220-010000-immortal-x86_64-compile",
          "entries": [
            { "seq": 1, "ts_ms": 1000, "stream": "stdout", "level": "info", "text": "Building..." },
            { "seq": 2, "ts_ms": 1050, "stream": "stderr", "level": "error", "text": "error: missing dep" }
          ]
        }
        """;

        var ev = JsonSerializer.Deserialize<ServerEvent>(logBatchEvent, OwbmJson.Options);
        var batch = Assert.IsType<TaskLogBatchEvent>(ev);
        Assert.Equal(2, batch.Entries.Count);
        Assert.Equal(LogLevelDto.Error, batch.Entries[1].Level);
        Assert.Equal(LogStreamDto.Stderr, batch.Entries[1].Stream);
    }

    [Fact]
    public void ProtocolSchemaSnapshots_MatchClientVersion()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "protocol")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var openApiPath = Path.Combine(dir.FullName, "protocol", "openapi.json");
        var wsSchemaPath = Path.Combine(dir.FullName, "protocol", "ws-events.schema.json");
        Assert.True(File.Exists(openApiPath), "protocol/openapi.json must exist");
        Assert.True(File.Exists(wsSchemaPath), "protocol/ws-events.schema.json must exist");

        using var openApiDoc = JsonDocument.Parse(File.ReadAllText(openApiPath));
        Assert.Equal(ProtocolConstants.ProtocolVersion, openApiDoc.RootElement.GetProperty("info").GetProperty("version").GetString());
        Assert.True(openApiDoc.RootElement.GetProperty("paths").TryGetProperty("/api/v1/kconfig/session/open", out _));
        Assert.True(openApiDoc.RootElement.GetProperty("paths").TryGetProperty("/api/v1/pipelines", out _));
        Assert.True(openApiDoc.RootElement.GetProperty("paths").TryGetProperty("/api/v1/packages/feeds", out _));

        using var wsDoc = JsonDocument.Parse(File.ReadAllText(wsSchemaPath));
        Assert.Equal(ProtocolConstants.ProtocolVersion, wsDoc.RootElement.GetProperty("protocol_version").GetString());
    }

    [Fact]
    public void DeserializesPhase2EventsPipelinesAndPackages()
    {
        const string stepEventJson = """
        {
          "type": "task_step_changed",
          "run_id": "run-pipe-1",
          "step_index": 1,
          "step_name": "安装自定义包",
          "status": "succeeded",
          "duration_ms": 420
        }
        """;
        var stepEv = Assert.IsType<TaskStepChangedEvent>(JsonSerializer.Deserialize<ServerEvent>(stepEventJson, OwbmJson.Options));
        Assert.Equal(1, stepEv.StepIndex);
        Assert.Equal("succeeded", stepEv.Status);

        const string pipelineJson = """
        {
          "schema": 1,
          "pipelines": [
            {
              "id": "p1",
              "name": "Build Hook",
              "description": "demo",
              "enabled": true,
              "targets": ["x86/64"],
              "trigger": "pre_build",
              "steps": [
                {
                  "name": "Shell",
                  "enabled": true,
                  "kind": { "type": "shell", "command": "echo ok", "workdir": "src_dir" },
                  "continue_on_error": false
                },
                {
                  "name": "Pkg",
                  "enabled": true,
                  "kind": { "type": "package_install", "packages": ["luci-app-foo"] },
                  "continue_on_error": true
                }
              ]
            }
          ]
        }
        """;
        var store = JsonSerializer.Deserialize<PipelineStoreDto>(pipelineJson, OwbmJson.Options);
        Assert.NotNull(store);
        Assert.Single(store.Pipelines);
        Assert.Equal(PipelineTriggerDto.PreBuild, store.Pipelines[0].Trigger);
        var shellStep = Assert.IsType<ShellStepKind>(store.Pipelines[0].Steps[0].Kind);
        Assert.Equal(StepWorkdirDto.SrcDir, shellStep.Workdir);
        var pkgStep = Assert.IsType<PackageInstallStepKind>(store.Pipelines[0].Steps[1].Kind);
        Assert.Contains("luci-app-foo", pkgStep.Packages);
    }
}
