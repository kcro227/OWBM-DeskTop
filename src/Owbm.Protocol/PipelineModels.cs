using System.Text.Json.Serialization;

namespace Owbm.Protocol;

public sealed record CustomScriptDto(
    string FileName,
    string ShortName,
    string Interpreter,
    string Description);

public sealed record ScriptsResponse(
    string OwbmTarget,
    string ScriptsDir,
    IReadOnlyList<CustomScriptDto> Scripts);

public sealed record ScriptContentDto(
    string FileName,
    string ShortName,
    string Interpreter,
    string Description,
    string Content);

public sealed record SaveScriptRequest(string Content);

public sealed record RunScriptRequest(string Args = "");

[JsonConverter(typeof(JsonStringEnumConverter<PipelineTriggerDto>))]
public enum PipelineTriggerDto
{
    [JsonStringEnumMemberName("manual")]
    Manual,
    [JsonStringEnumMemberName("pre_build")]
    PreBuild,
    [JsonStringEnumMemberName("post_build_success")]
    PostBuildSuccess,
    [JsonStringEnumMemberName("post_build_always")]
    PostBuildAlways
}

[JsonConverter(typeof(JsonStringEnumConverter<StepWorkdirDto>))]
public enum StepWorkdirDto
{
    [JsonStringEnumMemberName("project_root")]
    ProjectRoot,
    [JsonStringEnumMemberName("src_dir")]
    SrcDir,
    [JsonStringEnumMemberName("custom_dir")]
    CustomDir
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SourceInitStepKind), "source_init")]
[JsonDerivedType(typeof(SourceFeedsStepKind), "source_feeds")]
[JsonDerivedType(typeof(DefconfigStepKind), "defconfig")]
[JsonDerivedType(typeof(DownloadStepKind), "download")]
[JsonDerivedType(typeof(BuildStepKind), "build")]
[JsonDerivedType(typeof(CustomScriptStepKind), "custom_script")]
[JsonDerivedType(typeof(ShellStepKind), "shell")]
[JsonDerivedType(typeof(PackageInstallStepKind), "package_install")]
public abstract record PipelineStepKindDto;

public sealed record SourceInitStepKind(bool ForceReclone = false) : PipelineStepKindDto;
public sealed record SourceFeedsStepKind() : PipelineStepKindDto;
public sealed record DefconfigStepKind() : PipelineStepKindDto;
public sealed record DownloadStepKind(string Args = "-j8 V=s") : PipelineStepKindDto;
public sealed record BuildStepKind(string Args = "") : PipelineStepKindDto;
public sealed record CustomScriptStepKind(string Script, string Args = "") : PipelineStepKindDto;
public sealed record ShellStepKind(string Command, StepWorkdirDto Workdir = StepWorkdirDto.ProjectRoot) : PipelineStepKindDto;
public sealed record PackageInstallStepKind(IReadOnlyList<string> Packages) : PipelineStepKindDto;

public sealed record PipelineStepDto(
    string Name,
    bool Enabled,
    PipelineStepKindDto Kind,
    bool ContinueOnError = false);

public sealed record PipelineDto(
    string Id,
    string Name,
    string Description,
    bool Enabled,
    IReadOnlyList<string> Targets,
    PipelineTriggerDto Trigger,
    IReadOnlyList<PipelineStepDto> Steps);

public sealed record PipelineStoreDto(
    uint Schema,
    IReadOnlyList<PipelineDto> Pipelines);

public sealed record PipelineTemplatesResponse(IReadOnlyList<PipelineDto> Templates);
