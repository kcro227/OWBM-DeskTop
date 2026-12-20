using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Owbm.Core.Client;
using Owbm.Protocol;

namespace Owbm.Desktop.ViewModels;

public sealed partial class EditablePipelineStep : ObservableObject
{
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _continueOnError;
    [ObservableProperty] private int _kindIndex; // 0:SourceInit,1:Feeds,2:Defconfig,3:Download,4:Build,5:CustomScript,6:Shell,7:PackageInstall
    [ObservableProperty] private string _param1 = string.Empty; // script / shell command / args / packages CSV
    [ObservableProperty] private string _param2 = string.Empty; // script args
    [ObservableProperty] private int _workdirIndex; // 0:ProjectRoot, 1:SrcDir, 2:CustomDir
    [ObservableProperty] private bool _forceReclone;
    [ObservableProperty] private string _liveStatus = string.Empty;

    public string KindLabel => KindIndex switch
    {
        0 => ForceReclone ? "重新克隆源码" : "下载/更新源码",
        1 => "拉取并安装 Feeds",
        2 => "make defconfig",
        3 => "make download",
        4 => "编译固件 (owbm build)",
        5 => "自定义脚本",
        6 => "Shell 命令",
        7 => "安装自定义包",
        _ => "步骤"
    };

    public static EditablePipelineStep FromDto(PipelineStepDto dto)
    {
        var s = new EditablePipelineStep
        {
            Name = dto.Name,
            Enabled = dto.Enabled,
            ContinueOnError = dto.ContinueOnError
        };
        switch (dto.Kind)
        {
            case SourceInitStepKind si:
                s.KindIndex = 0;
                s.ForceReclone = si.ForceReclone;
                break;
            case SourceFeedsStepKind:
                s.KindIndex = 1;
                break;
            case DefconfigStepKind:
                s.KindIndex = 2;
                break;
            case DownloadStepKind dl:
                s.KindIndex = 3;
                s.Param1 = dl.Args;
                break;
            case BuildStepKind b:
                s.KindIndex = 4;
                s.Param1 = b.Args;
                break;
            case CustomScriptStepKind cs:
                s.KindIndex = 5;
                s.Param1 = cs.Script;
                s.Param2 = cs.Args;
                break;
            case ShellStepKind sh:
                s.KindIndex = 6;
                s.Param1 = sh.Command;
                s.WorkdirIndex = (int)sh.Workdir;
                break;
            case PackageInstallStepKind pkg:
                s.KindIndex = 7;
                s.Param1 = string.Join(", ", pkg.Packages);
                break;
        }
        return s;
    }

    public PipelineStepDto ToDto()
    {
        PipelineStepKindDto kind = KindIndex switch
        {
            0 => new SourceInitStepKind(ForceReclone),
            1 => new SourceFeedsStepKind(),
            2 => new DefconfigStepKind(),
            3 => new DownloadStepKind(string.IsNullOrWhiteSpace(Param1) ? "-j8 V=s" : Param1.Trim()),
            4 => new BuildStepKind(Param1.Trim()),
            5 => new CustomScriptStepKind(Param1.Trim(), Param2.Trim()),
            6 => new ShellStepKind(Param1, (StepWorkdirDto)Math.Clamp(WorkdirIndex, 0, 2)),
            7 => new PackageInstallStepKind(
                Param1.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()),
            _ => new ShellStepKind(Param1)
        };
        return new PipelineStepDto(Name.Trim(), Enabled, kind, ContinueOnError);
    }
}

public sealed partial class EditablePipeline : ObservableObject
{
    [ObservableProperty] private string _id = string.Empty;
    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private string _description = string.Empty;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _targetsCsv = string.Empty;
    [ObservableProperty] private int _triggerIndex;

    public ObservableCollection<EditablePipelineStep> Steps { get; } = [];

    public string TriggerBadge => TriggerIndex switch
    {
        1 => "构建前",
        2 => "构建成功后",
        3 => "构建结束后",
        _ => "手动"
    };

    partial void OnTriggerIndexChanged(int value) => OnPropertyChanged(nameof(TriggerBadge));

    public static EditablePipeline FromDto(PipelineDto dto)
    {
        var p = new EditablePipeline
        {
            Id = dto.Id,
            Name = dto.Name,
            Description = dto.Description,
            Enabled = dto.Enabled,
            TargetsCsv = string.Join(", ", dto.Targets),
            TriggerIndex = (int)dto.Trigger
        };
        foreach (var st in dto.Steps)
            p.Steps.Add(EditablePipelineStep.FromDto(st));
        return p;
    }

    public PipelineDto ToDto()
    {
        var targets = TargetsCsv
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        return new PipelineDto(
            string.IsNullOrWhiteSpace(Id) ? $"pl-{Guid.NewGuid().ToString("N")[..8]}" : Id.Trim(),
            string.IsNullOrWhiteSpace(Name) ? "未命名流水线" : Name.Trim(),
            Description.Trim(),
            Enabled,
            targets,
            (PipelineTriggerDto)Math.Clamp(TriggerIndex, 0, 3),
            Steps.Select(s => s.ToDto()).ToList());
    }
}

public partial class PipelinesViewModel : ObservableObject
{
    private readonly OwbmConnectionSession _conn;
    private readonly Func<bool> _canMutate;
    private readonly Action<string> _notify;
    private readonly Action<TaskSummary> _onTaskStarted;

    [ObservableProperty] private int _selectedSubTabIndex; // 0: Pipelines, 1: Custom Scripts
    public bool IsPipelinesSubTab => SelectedSubTabIndex == 0;
    public bool IsScriptsSubTab => SelectedSubTabIndex == 1;

    partial void OnSelectedSubTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsPipelinesSubTab));
        OnPropertyChanged(nameof(IsScriptsSubTab));
    }

    // Pipelines
    public ObservableCollection<EditablePipeline> Pipelines { get; } = [];
    public ObservableCollection<PipelineDto> Templates { get; } = [];
    [ObservableProperty] private EditablePipeline? _selectedPipeline;
    [ObservableProperty] private EditablePipelineStep? _selectedStep;
    [ObservableProperty] private int _newStepKindIndex = 6; // Shell default
    [ObservableProperty] private string _newStepName = "自定义 Shell 步骤";
    [ObservableProperty] private string _newStepParam1 = "echo \"Hello from $OWBM_TARGET / $OWBM_OWRT_TARGET\"";

    // Custom Scripts
    public ObservableCollection<CustomScriptDto> Scripts { get; } = [];
    [ObservableProperty] private CustomScriptDto? _selectedScript;
    [ObservableProperty] private string _scriptsDirText = string.Empty;
    [ObservableProperty] private string _editingScriptName = string.Empty;
    [ObservableProperty] private string _editingScriptContent = string.Empty;
    [ObservableProperty] private string _scriptRunArgs = string.Empty;
    [ObservableProperty] private string _newScriptName = "custom_hook.sh";

    public PipelinesViewModel(
        OwbmConnectionSession conn,
        Func<bool> canMutate,
        Action<string> notify,
        Action<TaskSummary> onTaskStarted)
    {
        _conn = conn;
        _canMutate = canMutate;
        _notify = notify;
        _onTaskStarted = onTaskStarted;
    }

    partial void OnSelectedScriptChanged(CustomScriptDto? value)
    {
        if (value is not null)
            _ = LoadScriptContentAsync(value.FileName);
    }

    [RelayCommand]
    public void SwitchSubTab(string idx)
    {
        if (int.TryParse(idx, out var n))
            SelectedSubTabIndex = n;
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        var api = _conn.Api;
        if (api is null) return;
        try
        {
            var store = await api.GetPipelinesAsync();
            var keepId = SelectedPipeline?.Id;
            Pipelines.Clear();
            foreach (var p in store.Pipelines)
                Pipelines.Add(EditablePipeline.FromDto(p));
            SelectedPipeline = Pipelines.FirstOrDefault(p => p.Id == keepId) ?? Pipelines.FirstOrDefault();

            var tpl = await api.GetPipelineTemplatesAsync();
            Templates.Clear();
            foreach (var t in tpl.Templates)
                Templates.Add(t);

            var sc = await api.GetScriptsAsync();
            ScriptsDirText = sc.ScriptsDir;
            var keepSc = SelectedScript?.FileName;
            Scripts.Clear();
            foreach (var s in sc.Scripts)
                Scripts.Add(s);
            SelectedScript = Scripts.FirstOrDefault(s => s.FileName == keepSc) ?? Scripts.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _notify($"加载脚本与流水线失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public void AddNewPipeline()
    {
        var p = new EditablePipeline
        {
            Id = $"pl-{Guid.NewGuid().ToString("N")[..8]}",
            Name = $"新建流水线 #{Pipelines.Count + 1}",
            Description = "自定义多步骤自动化流程",
            Enabled = true,
            TriggerIndex = 0
        };
        Pipelines.Add(p);
        SelectedPipeline = p;
    }

    [RelayCommand]
    public void ImportTemplate(PipelineDto? tpl)
    {
        if (tpl is null) return;
        var clone = EditablePipeline.FromDto(tpl);
        clone.Id = $"tpl-{Guid.NewGuid().ToString("N")[..8]}";
        Pipelines.Add(clone);
        SelectedPipeline = clone;
        _notify($"已导入内置模板「{tpl.Name}」，点击「保存全部流水线」生效。");
    }

    [RelayCommand]
    public void DeleteSelectedPipeline()
    {
        if (SelectedPipeline is null) return;
        Pipelines.Remove(SelectedPipeline);
        SelectedPipeline = Pipelines.FirstOrDefault();
    }

    [RelayCommand]
    public void AddStepToSelectedPipeline()
    {
        if (SelectedPipeline is null) return;
        var step = new EditablePipelineStep
        {
            Name = string.IsNullOrWhiteSpace(NewStepName) ? "新步骤" : NewStepName.Trim(),
            Enabled = true,
            KindIndex = NewStepKindIndex,
            Param1 = NewStepParam1
        };
        SelectedPipeline.Steps.Add(step);
        SelectedStep = step;
    }

    [RelayCommand]
    public void MoveStepUp(EditablePipelineStep? step)
    {
        if (SelectedPipeline is null || step is null) return;
        int idx = SelectedPipeline.Steps.IndexOf(step);
        if (idx > 0) SelectedPipeline.Steps.Move(idx, idx - 1);
    }

    [RelayCommand]
    public void MoveStepDown(EditablePipelineStep? step)
    {
        if (SelectedPipeline is null || step is null) return;
        int idx = SelectedPipeline.Steps.IndexOf(step);
        if (idx >= 0 && idx < SelectedPipeline.Steps.Count - 1) SelectedPipeline.Steps.Move(idx, idx + 1);
    }

    [RelayCommand]
    public void RemoveStep(EditablePipelineStep? step)
    {
        if (SelectedPipeline is null || step is null) return;
        SelectedPipeline.Steps.Remove(step);
    }

    [RelayCommand]
    public async Task SaveAllPipelinesAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate()) return;
        try
        {
            var dto = new PipelineStoreDto(1, Pipelines.Select(p => p.ToDto()).ToList());
            await api.SavePipelinesAsync(dto);
            _notify($"已保存 {Pipelines.Count} 条流水线到服务端 pipelines.json。");
        }
        catch (Exception ex)
        {
            _notify($"保存流水线失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RunSelectedPipelineAsync()
    {
        var api = _conn.Api;
        if (api is null || SelectedPipeline is null || !_canMutate()) return;
        try
        {
            // Persist latest edits first so server executes exact steps shown
            await SaveAllPipelinesAsync();
            foreach (var st in SelectedPipeline.Steps) st.LiveStatus = "等待中";
            var summary = await api.RunPipelineAsync(SelectedPipeline.Id);
            _onTaskStarted(summary);
            _notify($"已启动流水线「{SelectedPipeline.Name}」");
        }
        catch (Exception ex)
        {
            _notify($"启动流水线失败：{ex.Message}");
        }
    }

    public void HandleStepChanged(TaskStepChangedEvent ev)
    {
        if (SelectedPipeline is null) return;
        if (ev.StepIndex >= 0 && ev.StepIndex < SelectedPipeline.Steps.Count)
        {
            SelectedPipeline.Steps[ev.StepIndex].LiveStatus = ev.Status switch
            {
                "running" => "执行中",
                "succeeded" => $"完成 · {ev.DurationMs / 1000.0:F1}s",
                "failed" => $"失败 · {ev.DurationMs / 1000.0:F1}s",
                "skipped" => "已跳过",
                _ => ev.Status
            };
        }
    }

    private async Task LoadScriptContentAsync(string fileName)
    {
        var api = _conn.Api;
        if (api is null) return;
        try
        {
            var doc = await api.GetScriptContentAsync(fileName);
            EditingScriptName = doc.FileName;
            EditingScriptContent = doc.Content;
        }
        catch (Exception ex)
        {
            _notify($"读取脚本 {fileName} 失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task CreateNewScriptAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || string.IsNullOrWhiteSpace(NewScriptName)) return;
        var name = NewScriptName.Trim();
        var starter = name.EndsWith(".py", StringComparison.OrdinalIgnoreCase)
            ? "#!/usr/bin/env python3\n# 描述：自定义构建脚本\nimport os\nprint('OWBM_TARGET =', os.environ.get('OWBM_TARGET'))\n"
            : "#!/usr/bin/env bash\n# 描述：自定义构建脚本\nset -euo pipefail\necho \"Target: ${OWBM_TARGET:-} / ${OWBM_OWRT_TARGET:-}\"\n";
        try
        {
            await api.SaveScriptAsync(name, starter);
            await RefreshAsync();
            SelectedScript = Scripts.FirstOrDefault(s => s.FileName == name);
            _notify($"已创建脚本 {name}");
        }
        catch (Exception ex)
        {
            _notify($"创建脚本失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task SaveCurrentScriptAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || string.IsNullOrWhiteSpace(EditingScriptName)) return;
        try
        {
            await api.SaveScriptAsync(EditingScriptName, EditingScriptContent);
            _notify($"已保存脚本 {EditingScriptName}");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _notify($"保存脚本失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task DeleteCurrentScriptAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || string.IsNullOrWhiteSpace(EditingScriptName)) return;
        try
        {
            var res = await api.DeleteScriptAsync(EditingScriptName);
            EditingScriptName = string.Empty;
            EditingScriptContent = string.Empty;
            _notify(res.Message);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            _notify($"删除脚本失败：{ex.Message}");
        }
    }

    [RelayCommand]
    public async Task RunCurrentScriptAsync()
    {
        var api = _conn.Api;
        if (api is null || !_canMutate() || string.IsNullOrWhiteSpace(EditingScriptName)) return;
        try
        {
            await api.SaveScriptAsync(EditingScriptName, EditingScriptContent);
            var summary = await api.RunScriptAsync(EditingScriptName, ScriptRunArgs);
            _onTaskStarted(summary);
            _notify($"已启动脚本 {EditingScriptName}");
        }
        catch (Exception ex)
        {
            _notify($"执行脚本失败：{ex.Message}");
        }
    }
}
