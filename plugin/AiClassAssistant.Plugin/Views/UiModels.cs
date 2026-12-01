using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using AiClassAssistant.Plugin.Services;
using ClassIsland.Shared;

namespace AiClassAssistant.Plugin.Views;

/// <summary>
/// UI 反射适配层。界面只按"属性名"读取业务服务与配置，避免与并行开发中的服务实现产生编译耦合；
/// 服务缺位或字段缺失时返回占位值，保证界面不白屏、不崩溃。
/// </summary>
internal static class Ui
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;

    public static object? Get(object? target, params string[] names)
    {
        if (target is null) return null;
        var type = target.GetType();
        foreach (var name in names)
        {
            var prop = type.GetProperty(name, Flags);
            if (prop is null || !prop.CanRead) continue;
            try
            {
                var value = prop.GetValue(target);
                if (value is not null) return value;
            }
            catch
            {
                // 忽略属性 getter 异常，继续尝试下一个候选名
            }
        }
        return null;
    }

    public static string GetString(object? target, string fallback, params string[] names)
    {
        var value = Get(target, names)?.ToString();
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    public static double GetDouble(object? target, double fallback, params string[] names)
    {
        var value = Get(target, names);
        return value switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            decimal m => (double)m,
            string s when double.TryParse(s, out var parsed) => parsed,
            _ => fallback
        };
    }

    public static bool GetBool(object? target, bool fallback, params string[] names)
    {
        var value = Get(target, names);
        return value switch
        {
            bool b => b,
            int i => i != 0,
            string s when bool.TryParse(s, out var parsed) => parsed,
            _ => fallback
        };
    }

    public static void Set(object? target, string name, object? value)
    {
        if (target is null) return;
        var prop = target.GetType().GetProperty(name, Flags);
        if (prop is null || !prop.CanWrite) return;
        try
        {
            object? converted = value;
            if (converted is not null && prop.PropertyType != converted.GetType())
            {
                if (prop.PropertyType == typeof(string)) converted = converted.ToString();
                else if (prop.PropertyType.IsEnum && converted is string text) converted = Enum.Parse(prop.PropertyType, text, true);
                else converted = Convert.ChangeType(converted, prop.PropertyType);
            }
            prop.SetValue(target, converted);
        }
        catch
        {
            // 配置模型尚未提供该字段时静默跳过，等待 core 层补齐
        }
    }

    public static IEnumerable? AsItems(object? value) => value is IEnumerable items and not string ? items : null;

    /// <summary>按完整类型名从 ClassIsland 主机解析服务，类型不存在时返回 null。</summary>
    public static object? ResolveService(string fullName)
    {
        try
        {
            var type = typeof(AssistantService).Assembly.GetType(fullName)
                       ?? AppDomain.CurrentDomain.GetAssemblies()
                           .Select(a => a.GetType(fullName))
                           .FirstOrDefault(t => t is not null);
            if (type is null) return null;
            var method = typeof(IAppHost).GetMethod("TryGetService", BindingFlags.Public | BindingFlags.Static)
                         ?? typeof(IAppHost).GetMethod("GetService", BindingFlags.Public | BindingFlags.Static);
            return method?.MakeGenericMethod(type).Invoke(null, null);
        }
        catch
        {
            return null;
        }
    }

    public static object? Invoke(object? target, string name, params object?[] args)
    {
        if (target is null) return null;
        try
        {
            var method = target.GetType().GetMethods(Flags)
                .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length);
            return method?.Invoke(target, args);
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>主界面组件的一条今日课表展示项。</summary>
public sealed class LessonDisplay
{
    public string Subject { get; set; } = "";
    public string Time { get; set; } = "";
    public bool IsCurrent { get; set; }
}

/// <summary>主界面组件的视图模型：定时从 AssistantService 拉取状态。</summary>
public sealed class AssistantViewModel : INotifyPropertyChanged
{
    private readonly List<(object Target, EventInfo Event, EventHandler Handler)> _subscriptions = new();
    private AssistantService? _service;
    private object? _settings;
    private EventHandler? _serviceHandler;
    private PropertyChangedEventHandler? _settingsHandler;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    public ObservableCollection<LessonDisplay> TodaySchedule { get; } = new();
    public ObservableCollection<double> RecentDb { get; } = new();

    private string _currentSubject = "暂无课程";
    public string CurrentSubject { get => _currentSubject; private set => Set(ref _currentSubject, value, nameof(CurrentSubject)); }

    private string _currentClass = "—";
    public string CurrentClass { get => _currentClass; private set => Set(ref _currentClass, value, nameof(CurrentClass)); }

    private string _currentTimeRange = "—";
    public string CurrentTimeRange { get => _currentTimeRange; private set => Set(ref _currentTimeRange, value, nameof(CurrentTimeRange)); }

    private string _countdownText = "等待课程开始";
    public string CountdownText { get => _countdownText; private set => Set(ref _countdownText, value, nameof(CountdownText)); }

    private double _progressPercent;
    public double ProgressPercent { get => _progressPercent; private set => Set(ref _progressPercent, value, nameof(ProgressPercent)); }

    private string _stateText = "待机中";
    public string StateText { get => _stateText; private set => Set(ref _stateText, value, nameof(StateText)); }

    private string _averageDbText = "0 dB";
    public string AverageDbText { get => _averageDbText; private set => Set(ref _averageDbText, value, nameof(AverageDbText)); }

    private string _modelName = "未配置";
    public string ModelName { get => _modelName; private set => Set(ref _modelName, value, nameof(ModelName)); }

    private bool _isRecording;
    public bool IsRecording { get => _isRecording; private set => Set(ref _isRecording, value, nameof(IsRecording)); }

    private bool _tunnelConnected;
    public bool TunnelConnected { get => _tunnelConnected; private set => Set(ref _tunnelConnected, value, nameof(TunnelConnected)); }

    private bool _monitoringEnabled;
    public bool MonitoringEnabled { get => _monitoringEnabled; private set => Set(ref _monitoringEnabled, value, nameof(MonitoringEnabled)); }

    private bool _isOvertime;
    public bool IsOvertime { get => _isOvertime; private set => Set(ref _isOvertime, value, nameof(IsOvertime)); }

    private bool _hasLesson;
    public bool HasLesson { get => _hasLesson; private set => Set(ref _hasLesson, value, nameof(HasLesson)); }

    private bool _hasSchedule;
    public bool HasSchedule { get => _hasSchedule; private set => Set(ref _hasSchedule, value, nameof(HasSchedule)); }

    public string ModelText => $"模型  {ModelName}";
    public string RecordText => IsRecording ? "课堂记录中" : (IsOvertime ? "拖堂观察中" : "监控待机");
    public string TunnelText => TunnelConnected ? "隧道已连接" : "隧道未连接";
    public string HeaderStatus => IsRecording ? "运行中" : "待机中";

    public void Attach(AssistantService? service, object? settings)
    {
        Detach();
        _service = service;
        _settings = settings;
        _serviceHandler = (_, _) => Refresh();

        if (service is not null)
        {
            foreach (var ev in service.GetType().GetEvents(BindingFlags.Public | BindingFlags.Instance))
            {
                if (ev.EventHandlerType != typeof(EventHandler)) continue;
                try
                {
                    ev.AddEventHandler(service, _serviceHandler);
                    _subscriptions.Add((service, ev, _serviceHandler));
                }
                catch
                {
                    // 忽略无法订阅的事件
                }
            }
        }
        if (settings is INotifyPropertyChanged notifier)
        {
            _settingsHandler = (_, _) => Refresh();
            notifier.PropertyChanged += _settingsHandler;
        }
        Refresh();
    }

    public void Detach()
    {
        foreach (var (target, ev, handler) in _subscriptions)
        {
            try { ev.RemoveEventHandler(target, handler); } catch { /* 忽略 */ }
        }
        _subscriptions.Clear();
        if (_settings is INotifyPropertyChanged notifier && _settingsHandler is not null)
            notifier.PropertyChanged -= _settingsHandler;
        _settingsHandler = null;
        _serviceHandler = null;
        _service = null;
        _settings = null;
    }

    public void Refresh()
    {
        var session = Ui.Get(_service, "CurrentSession");
        var lesson = Ui.Get(session, "Lesson");
        var subject = Ui.GetString(session, "", "Subject", "Name", "CourseName");
        if (string.IsNullOrEmpty(subject)) subject = Ui.GetString(lesson, "", "Subject", "Name");
        if (string.IsNullOrEmpty(subject)) subject = Ui.GetString(_service, "", "CurrentSubject");
        CurrentSubject = string.IsNullOrEmpty(subject) ? "暂无课程" : subject;
        HasLesson = CurrentSubject != "暂无课程";

        var className = Ui.GetString(session, "", "ClassName", "Class", "Classroom");
        if (string.IsNullOrEmpty(className)) className = Ui.GetString(lesson, "", "ClassName");
        CurrentClass = string.IsNullOrEmpty(className) ? "—" : className;

        var start = Ui.Get(session, "StartTime");
        var end = Ui.Get(session, "EndTime");
        var range = Ui.GetString(session, "", "TimeRange");
        if (string.IsNullOrEmpty(range))
        {
            var startText = FormatTime(start);
            var endText = FormatTime(end);
            range = startText.Length > 0 && endText.Length > 0 ? $"{startText}-{endText}" : "—";
        }
        CurrentTimeRange = range;
        CountdownText = BuildCountdown(_service, start, end);
        ProgressPercent = BuildProgress(start, end);

        var state = Ui.GetString(_service, "", "State", "SessionState");
        StateText = MapState(state);
        IsRecording = Ui.GetBool(_service, false, "IsRecording") || StateText == "课堂记录中";
        IsOvertime = Ui.GetBool(_service, false, "IsOvertime", "IsDelayed");
        AverageDbText = $"{Ui.GetDouble(_service, 0, "AverageDb", "AvgDb"):0} dB";
        ModelName = FirstNonEmpty(Ui.GetString(_service, "", "ModelName"), Ui.GetString(_settings, "", "Model"), "未配置");
        TunnelConnected = Ui.GetBool(_service, false, "TunnelConnected");
        MonitoringEnabled = Ui.GetBool(_service, false, "MonitoringEnabled") ||
                            Ui.GetBool(_settings, false, "MonitorEnabled", "MonitoringEnabled");

        RefreshSchedule();
        RefreshDb();
        Raise(nameof(ModelText));
        Raise(nameof(RecordText));
        Raise(nameof(TunnelText));
        Raise(nameof(HeaderStatus));
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static string FormatTime(object? value) => value switch
    {
        DateTime dt => dt.ToString("HH:mm"),
        TimeSpan ts => $"{ts.Hours:00}:{ts.Minutes:00}",
        string s when s.Length >= 5 => s.Substring(0, 5),
        _ => ""
    };

    private static DateTime ToDateTime(object? value, DateTime fallback) => value switch
    {
        DateTime dt => dt,
        TimeSpan ts => DateTime.Today.Add(ts),
        string s when DateTime.TryParse(s, out var parsed) => parsed,
        _ => fallback
    };

    private static string BuildCountdown(object? service, object? start, object? end)
    {
        var direct = Ui.GetString(service, "", "CountdownText", "RemainingText");
        if (!string.IsNullOrEmpty(direct)) return direct;
        var endDt = ToDateTime(end, default);
        if (endDt == default) return "等待课程开始";
        var left = endDt - DateTime.Now;
        if (left <= TimeSpan.Zero) return "已下课";
        if (left.TotalHours >= 1) return $"距下课 {(int)left.TotalHours} 小时 {left.Minutes} 分钟";
        return $"距下课 {Math.Max(1, (int)Math.Ceiling(left.TotalMinutes))} 分钟";
    }

    private static double BuildProgress(object? start, object? end)
    {
        var startDt = ToDateTime(start, default);
        var endDt = ToDateTime(end, default);
        if (startDt == default || endDt == default || endDt <= startDt) return 0;
        var total = (endDt - startDt).TotalMinutes;
        var elapsed = (DateTime.Now - startDt).TotalMinutes;
        return Math.Clamp(elapsed / total * 100, 0, 100);
    }

    private static string MapState(string state)
    {
        if (state.Contains("Class", StringComparison.OrdinalIgnoreCase) ||
            state.Contains("Record", StringComparison.OrdinalIgnoreCase) ||
            state.Contains("上课", StringComparison.OrdinalIgnoreCase) ||
            state.Contains("记录", StringComparison.OrdinalIgnoreCase)) return "课堂记录中";
        if (state.Contains("Break", StringComparison.OrdinalIgnoreCase) || state.Contains("课间", StringComparison.OrdinalIgnoreCase)) return "课间休息";
        if (state.Contains("AfterSchool", StringComparison.OrdinalIgnoreCase) || state.Contains("放学", StringComparison.OrdinalIgnoreCase)) return "已放学";
        if (state.Contains("Over", StringComparison.OrdinalIgnoreCase) || state.Contains("拖堂", StringComparison.OrdinalIgnoreCase)) return "拖堂观察中";
        return string.IsNullOrEmpty(state) ? "待机中" : state;
    }

    private void RefreshSchedule()
    {
        TodaySchedule.Clear();
        foreach (var item in Ui.AsItems(Ui.Get(_service, "TodaySchedule")) ?? Array.Empty<object>())
        {
            var s = Ui.GetString(item, "", "Subject", "Name", "CourseName");
            if (string.IsNullOrWhiteSpace(s)) continue;
            var t = Ui.GetString(item, "", "TimeRange");
            if (string.IsNullOrEmpty(t))
            {
                var a = FormatTime(Ui.Get(item, "StartTime", "Start"));
                var b = FormatTime(Ui.Get(item, "EndTime", "End"));
                t = a.Length > 0 && b.Length > 0 ? $"{a}-{b}" : "—";
            }
            TodaySchedule.Add(new LessonDisplay { Subject = s, Time = t, IsCurrent = s == CurrentSubject });
        }
        HasSchedule = TodaySchedule.Count > 0;
    }

    private void RefreshDb()
    {
        RecentDb.Clear();
        var method = _service?.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => m.Name == "RecentDb" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(int));
        var raw = method is not null && _service is not null ? Ui.Invoke(_service, "RecentDb", 32) : Ui.Get(_service, "RecentDb");
        foreach (var item in Ui.AsItems(raw) ?? Array.Empty<object>())
        {
            var d = item switch
            {
                double v => v,
                int v => v,
                float v => v,
                _ => double.TryParse(item?.ToString(), out var parsed) ? parsed : 0
            };
            RecentDb.Add(d);
        }
    }
}

/// <summary>设置页视图模型：与 PluginSettings 双向同步，字段缺失时保持默认值。</summary>
public sealed class SettingsViewModel : INotifyPropertyChanged
{
    private readonly object? _settings;
    private readonly object? _tunnel;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Write(string property, object? value, params string[] names)
    {
        foreach (var name in names) Ui.Set(_settings, name, value);
        Raise(property);
    }

    public SettingsViewModel(object? settings, object? tunnel = null)
    {
        _settings = settings;
        _tunnel = tunnel;
    }

    public ObservableCollection<string> CommonModels { get; } = new()
    {
        "qwen3:1.7b", "qwen3:4b", "qwen2.5:7b", "qwen2.5-vl", "llava"
    };

    public ObservableCollection<string> Grades { get; } = new()
    {
        "小学", "初一", "初二", "初三", "高一", "高二", "高三"
    };

    public string Model
    {
        get => Ui.GetString(_settings, "qwen3:1.7b", "Model");
        set => Write(nameof(Model), value, "Model");
    }
    public string VisionModel
    {
        get => Ui.GetString(_settings, "qwen2.5-vl", "VisionModel", "Vision");
        set => Write(nameof(VisionModel), value, "VisionModel", "Vision");
    }
    public int KeepDays
    {
        get => (int)Ui.GetDouble(_settings, 14, "KeepDays", "RetentionDays");
        set => Write(nameof(KeepDays), value, "KeepDays", "RetentionDays");
    }
    public string TeacherName
    {
        get => Ui.GetString(_settings, "", "TeacherName");
        set => Write(nameof(TeacherName), value, "TeacherName");
    }
    public bool MonitoringEnabled
    {
        get => Ui.GetBool(_settings, false, "MonitorEnabled", "MonitoringEnabled");
        set => Write(nameof(MonitoringEnabled), value, "MonitorEnabled", "MonitoringEnabled");
    }
    public bool RecordCamera
    {
        get => Ui.GetBool(_settings, false, "RecordCamera");
        set => Write(nameof(RecordCamera), value, "RecordCamera");
    }
    public bool RecordAudio
    {
        get => Ui.GetBool(_settings, false, "RecordAudio");
        set => Write(nameof(RecordAudio), value, "RecordAudio");
    }
    public bool MonitorAlwaysRecord
    {
        get => Ui.GetBool(_settings, false, "MonitorAlwaysRecord");
        set => Write(nameof(MonitorAlwaysRecord), value, "MonitorAlwaysRecord");
    }
    public string OllamaUrl
    {
        get => Ui.GetString(_settings, "http://127.0.0.1:11434", "OllamaUrl", "OllamaBaseUrl");
        set => Write(nameof(OllamaUrl), value, "OllamaUrl", "OllamaBaseUrl");
    }
    public string CustomModelName
    {
        get => Ui.GetString(_settings, "aiclassassistant", "CustomModelName", "ModelTag");
        set => Write(nameof(CustomModelName), value, "CustomModelName", "ModelTag");
    }
    public string Grade
    {
        get => Ui.GetString(_settings, "", "Grade");
        set => Write(nameof(Grade), value, "Grade");
    }
    public string Region
    {
        get => Ui.GetString(_settings, "", "Region");
        set => Write(nameof(Region), value, "Region");
    }
    public string TunnelToken
    {
        get => Ui.GetString(_settings, "", "TunnelToken");
        set => Write(nameof(TunnelToken), value, "TunnelToken");
    }
    /// <summary>隧道代理规则：每行 "名称:端口"，读写 TunnelService.Rules。</summary>
    public string TunnelRules
    {
        get
        {
            var lines = new List<string>();
            foreach (var rule in Ui.AsItems(Ui.Get(_tunnel, "Rules")) ?? Array.Empty<object>())
            {
                var name = Ui.GetString(rule, "", "Name");
                if (name.Length > 0) lines.Add($"{name}:{(int)Ui.GetDouble(rule, 0, "Port")}");
            }
            return string.Join("\n", lines);
        }
        set
        {
            if (_tunnel is not null)
            {
                // 先删除所有旧规则再写入：否则用户编辑规则时旧项会残留、越积越多。
                foreach (var old in Ui.AsItems(Ui.Get(_tunnel, "Rules")) ?? Array.Empty<object>())
                {
                    var oldName = Ui.GetString(old, "", "Name");
                    if (oldName.Length > 0)
                    {
                        Ui.Invoke(_tunnel, "RemoveRule", oldName);
                    }
                }

                foreach (var line in (value ?? "").Split('\n'))
                {
                    var text = line.Trim();
                    if (text.Length == 0) continue;
                    var parts = text.Split(':', 2);
                    if (parts.Length != 2 || !int.TryParse(parts[1].Trim(), out var port)) continue;
                    Ui.Invoke(_tunnel, "AddRule", parts[0].Trim(), port);
                }
                Ui.Invoke(_tunnel, "Save");
            }
            Raise(nameof(TunnelRules));
        }
    }
    public bool TunnelEnabled
    {
        get => Ui.GetBool(_settings, false, "TunnelEnabled");
        set => Write(nameof(TunnelEnabled), value, "TunnelEnabled");
    }
    /// <summary>旧版 data/ 目录，供升级用户手动指定以读取历史座位表/导出/配置。</summary>
    public string LegacyDataRoot
    {
        get => Ui.GetString(_settings, "", "LegacyDataRoot");
        set => Write(nameof(LegacyDataRoot), value, "LegacyDataRoot");
    }
    public string VersionText => "AI 课堂助手 v4.0.0 · ClassIsland 插件版";
}

/// <summary>思维导图的分支节点。</summary>
public sealed class MindBranch
{
    public string Label { get; set; } = "";
    public ObservableCollection<string> Children { get; } = new();
}

/// <summary>课堂总结窗口视图模型：优先从 SummaryPipeline 读取，读不到则显示空态。</summary>
public sealed class SummaryViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    private string _title = "课堂总结";
    public string Title { get => _title; private set => Set(ref _title, value, nameof(Title)); }
    private string _meta = "";
    public string Meta { get => _meta; private set => Set(ref _meta, value, nameof(Meta)); }
    private string _starsText = "";
    public string StarsText { get => _starsText; private set => Set(ref _starsText, value, nameof(StarsText)); }
    private string _teacherSummary = "";
    public string TeacherSummary { get => _teacherSummary; private set => Set(ref _teacherSummary, value, nameof(TeacherSummary)); }
    private string _mindRoot = "本节课";
    public string MindRoot { get => _mindRoot; private set => Set(ref _mindRoot, value, nameof(MindRoot)); }
    private bool _hasData;
    public bool HasData { get => _hasData; private set => Set(ref _hasData, value, nameof(HasData)); }
    private bool _hasStudentPoints;
    public bool HasStudentPoints { get => _hasStudentPoints; private set => Set(ref _hasStudentPoints, value, nameof(HasStudentPoints)); }
    private bool _hasMindmap;
    public bool HasMindmap { get => _hasMindmap; private set => Set(ref _hasMindmap, value, nameof(HasMindmap)); }
    private double _averageDb;
    public double AverageDb { get => _averageDb; private set => Set(ref _averageDb, value, nameof(AverageDb)); }
    private double _peakDb;
    public double PeakDb { get => _peakDb; private set => Set(ref _peakDb, value, nameof(PeakDb)); }

    public ObservableCollection<string> Suggestions { get; } = new();
    public ObservableCollection<string> StudentPoints { get; } = new();
    public ObservableCollection<MindBranch> MindBranches { get; } = new();
    public ObservableCollection<double> DbPoints { get; } = new();
    public string DbStatsText => $"平均 {AverageDb:0} dB  •  峰值 {PeakDb:0} dB";
    public string EmptyMessage { get; } = "请先上一节课；课程结束后会自动生成本节课的课堂总结。";

    public void Load()
    {
        var assistant = Ui.ResolveService("AiClassAssistant.Plugin.Services.AssistantService");
        var session = Ui.Get(assistant, "CurrentSession");
        // 优先显示刚由「生成总结」按钮产出的 AI 文档；没有才用模板兜底，
        // 否则用户点生成看到的仍是模板内容，AI 结果只进了导出文件。
        object? doc = Ui.Get(assistant, "LastSummary");
        if (doc is null)
        {
            var pipeline = Ui.ResolveService("AiClassAssistant.Plugin.Services.SummaryPipeline");
            if (pipeline is not null)
            {
                var method = pipeline.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "GenerateFallback" && m.GetParameters().Length == 1);
                if (method is not null)
                {
                    try { doc = method.Invoke(pipeline, new[] { session }); }
                    catch { doc = null; }
                }
            }
        }

        Suggestions.Clear();
        StudentPoints.Clear();
        MindBranches.Clear();
        DbPoints.Clear();

        if (doc is null)
        {
            LoadFromLatestExport();
            return;
        }

        Title = FirstNonEmpty(Ui.GetString(doc, "", "Title"), "课堂总结");
        Meta = FirstNonEmpty(
            Ui.GetString(doc, "", "Meta", "Description"),
            BuildMeta(session),
            "");

        var teacher = FirstNonEmpty(Ui.GetString(doc, "", "RawMarkdown", "TeacherSummary", "Summary"), "");
        TeacherSummary = teacher;
        var stars = (int)Ui.GetDouble(doc, 0, "Stars");
        StarsText = stars > 0 ? new string('★', Math.Clamp(stars, 0, 5)) + new string('☆', 5 - Math.Clamp(stars, 0, 5)) : "";

        ParseTeacherDetails(teacher, Ui.Get(doc, "Advice"));
        ParseStudentSections(Ui.Get(doc, "KeyPoints"), Ui.Get(doc, "Difficulties"));
        ParseMindmap(Ui.GetString(doc, "", "MindmapMarkdown", "Mindmap"), null);

        var samples = Ui.Get(doc, "DbSamples") ?? Ui.Invoke(assistant, "RecentDb", 60);
        foreach (var item in Ui.AsItems(samples) ?? Array.Empty<object>())
        {
            var d = item switch
            {
                double v => v,
                int v => v,
                _ => double.TryParse(item?.ToString(), out var parsed) ? parsed : 0
            };
            DbPoints.Add(d);
        }
        AverageDb = Ui.GetDouble(doc, DbPoints.Count > 0 ? DbPoints.Average() : 0, "AvgDb", "AverageDb");
        PeakDb = DbPoints.Count > 0 ? DbPoints.Max() : Ui.GetDouble(doc, AverageDb, "PeakDb");
        Finish();
    }

    private void Finish()
    {
        HasStudentPoints = StudentPoints.Count > 0;
        HasMindmap = MindBranches.Count > 0;
        HasData = TeacherSummary.Length > 0 || Suggestions.Count > 0 || HasStudentPoints || DbPoints.Count > 0;
        Raise(nameof(DbStatsText));
    }

    /// <summary>无当前会话时从最近一次导出的 md 还原总结，避免白屏。</summary>
    private void LoadFromLatestExport()
    {
        try
        {
            var exporter = Ui.ResolveService("AiClassAssistant.Plugin.Services.Exporter");
            var root = Ui.GetString(exporter, "", "ExportRoot");
            if (root.Length == 0 || !Directory.Exists(root)) return;
            var file = Directory.GetFiles(root, "*.md", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (file is null) return;
            var markdown = File.ReadAllText(file);
            Title = "课堂总结 · " + Path.GetFileName(Path.GetDirectoryName(file) ?? "历史课程");
            Meta = $"历史记录 · {File.GetLastWriteTime(file):yyyy-MM-dd HH:mm}";
            TeacherSummary = markdown;
            ParseTeacherDetails(markdown, null);
            ParseStudentSections(null, null);
            ParseMindmap("", null);
            foreach (var line in markdown.Split('\n'))
            {
                var text = line.Trim().TrimStart('-', '*', '•').Trim();
                if (text.StartsWith("重点", StringComparison.Ordinal) || text.StartsWith("难点", StringComparison.Ordinal))
                    StudentPoints.Add(text);
            }
            var dbLine = markdown.Split('\n').FirstOrDefault(l => l.Contains("平均", StringComparison.Ordinal) && l.Contains("dB", StringComparison.Ordinal));
            if (dbLine is not null)
            {
                var start = dbLine.IndexOf("平均", StringComparison.Ordinal) + 2;
                var digits = new string(dbLine.Skip(start).SkipWhile(c => !char.IsDigit(c))
                    .TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
                if (double.TryParse(digits, out var db)) AverageDb = db;
            }
            Finish();
        }
        catch
        {
            HasData = false;
        }
    }

    private static string FirstNonEmpty(params string[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "";

    private static string BuildMeta(object? session)
    {
        var lesson = Ui.Get(session, "Lesson");
        var className = Ui.GetString(session, "", "ClassName", "Class");
        if (string.IsNullOrEmpty(className)) className = Ui.GetString(lesson, "", "ClassName");
        var start = FormatLessonTime(Ui.Get(session, "StartTime", "Start"), Ui.Get(lesson, "Start"));
        var end = FormatLessonTime(Ui.Get(session, "EndTime", "End"), Ui.Get(lesson, "End"));
        var range = start.Length > 0 && end.Length > 0 ? $"{start}-{end}" : Ui.GetString(lesson, "", "TimeRange");
        var date = Ui.Get(session, "StartTime") is DateTime dt ? dt.ToString("yyyy-MM-dd") : DateTime.Today.ToString("yyyy-MM-dd");
        var parts = new[] { className, range, date }.Where(s => !string.IsNullOrWhiteSpace(s));
        return string.Join("  •  ", parts);
    }

    private static string FormatLessonTime(object? primary, object? fallback)
    {
        if (primary is DateTime dt) return dt.ToString("HH:mm");
        if (primary is TimeSpan ts) return $"{ts.Hours:00}:{ts.Minutes:00}";
        var text = primary?.ToString() ?? fallback?.ToString() ?? "";
        return text.Length >= 5 ? text.Substring(0, 5) : text;
    }

    private void ParseStudentSections(object? keyPoints, object? difficulties)
    {
        foreach (var item in Ui.AsItems(keyPoints) ?? Array.Empty<object>())
        {
            var text = item?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text)) StudentPoints.Add("本节重点：" + text);
        }
        foreach (var item in Ui.AsItems(difficulties) ?? Array.Empty<object>())
        {
            var text = item?.ToString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text)) StudentPoints.Add("本节难点：" + text);
        }
    }

    private void ParseTeacherDetails(string teacher, object? suggestions)
    {
        foreach (var item in Ui.AsItems(suggestions) ?? Array.Empty<object>())
        {
            var text = item?.ToString();
            if (!string.IsNullOrWhiteSpace(text)) Suggestions.Add(text);
        }
        if (Suggestions.Count > 0 || string.IsNullOrWhiteSpace(teacher)) return;
        foreach (var line in teacher.Split('\n'))
        {
            var text = line.Trim().TrimStart('-', '*', '•').Trim();
            if (text.StartsWith("建议", StringComparison.Ordinal) ||
                text.StartsWith("可缩短", StringComparison.Ordinal) ||
                text.StartsWith("防拖堂", StringComparison.Ordinal)) Suggestions.Add(text);
        }
        if (Suggestions.Count == 0)
            foreach (var line in teacher.Split('\n').Take(3))
            {
                var text = line.Trim().TrimStart('-', '*', '•').Trim();
                if (text.Length > 0) Suggestions.Add(text);
            }
    }

    private void ParseStudentPoints(string student)
    {
        if (string.IsNullOrWhiteSpace(student)) return;
        foreach (var line in student.Split('\n'))
        {
            var text = line.Trim().TrimStart('-', '*', '•').Trim();
            if (text.Length > 0) StudentPoints.Add(text);
        }
    }

    private void ParseMindmap(string markdown, object? branches)
    {
        foreach (var item in Ui.AsItems(branches) ?? Array.Empty<object>())
        {
            var label = Ui.GetString(item, "", "Label", "Name", "Title");
            if (string.IsNullOrWhiteSpace(label)) continue;
            var branch = new MindBranch { Label = label };
            foreach (var child in Ui.AsItems(Ui.Get(item, "Children")) ?? Array.Empty<object>())
            {
                var text = child?.ToString();
                if (!string.IsNullOrWhiteSpace(text)) branch.Children.Add(text);
            }
            MindBranches.Add(branch);
        }
        if (MindBranches.Count > 0 || string.IsNullOrWhiteSpace(markdown)) return;

        MindBranch? current = null;
        foreach (var raw in markdown.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var indent = raw.Length - raw.TrimStart().Length;
            var text = raw.Trim().TrimStart('-', '*', '#').Trim();
            if (text.Length == 0) continue;
            if (indent == 0)
            {
                if (MindBranches.Count == 0) MindRoot = text;
                else { current = new MindBranch { Label = text }; MindBranches.Add(current); }
            }
            else if (current is not null) current.Children.Add(text);
        }
    }
}

/// <summary>课件上传列表项。</summary>
public sealed class UploadItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private string _name = "";
    public string Name { get => _name; set { _name = value; Raise(nameof(Name)); } }
    private string _path = "";
    public string Path { get => _path; set { _path = value; Raise(nameof(Path)); } }
    private double _progress;
    public double Progress { get => _progress; set { if (Math.Abs(_progress - value) < 0.01) return; _progress = value; Raise(nameof(Progress)); Raise(nameof(IsDone)); Raise(nameof(ProgressText)); } }
    private string _status = "待上传";
    public string Status { get => _status; set { _status = value; Raise(nameof(Status)); } }
    public bool IsDone => Progress >= 100;
    public string ProgressText => IsDone ? "已完成" : $"{Progress:0}%";
}

/// <summary>课件上传窗口视图模型。</summary>
public sealed class CoursewareViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public ObservableCollection<SubjectItem> Subjects { get; } = new();
    public ObservableCollection<UploadItem> Files { get; } = new();

    private SubjectItem? _selectedSubject;
    public SubjectItem? SelectedSubject
    {
        get => _selectedSubject;
        set { _selectedSubject = value; Raise(nameof(SelectedSubject)); }
    }

    private string _newSubjectName = "";
    public string NewSubjectName
    {
        get => _newSubjectName;
        set { _newSubjectName = value; Raise(nameof(NewSubjectName)); }
    }

    private string _statusText = "课件将按科目自动分类，保存到教室电脑的课件文件夹，无需登录，访问密钥由老师分享。";
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value, nameof(StatusText)); }
    private bool _hasFiles;
    public bool HasFiles { get => _hasFiles; private set => Set(ref _hasFiles, value, nameof(HasFiles)); }
    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    private readonly object? _settings;
    public CoursewareViewModel(object? settings = null)
    {
        _settings = settings;
        var configured = Ui.AsItems(Ui.Get(settings, "CoursewareSubjects"))?.OfType<string>().ToArray() ?? Array.Empty<string>();
        var names = configured.Length > 0
            ? configured
            : new[] { "语文", "数学", "英语", "物理", "化学", "生物", "历史", "地理", "政治" };
        foreach (var name in names) Subjects.Add(new SubjectItem { Name = name });
        SelectedSubject = Subjects.FirstOrDefault(s => s.Name == "数学") ?? Subjects.FirstOrDefault();
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            Files.Add(new UploadItem { Name = Path.GetFileName(path), Path = path });
        }
        HasFiles = Files.Count > 0;
    }

    public void AddSubject()
    {
        var name = NewSubjectName.Trim();
        if (name.Length == 0 || Subjects.Any(s => s.Name == name)) return;
        var subject = new SubjectItem { Name = name };
        Subjects.Add(subject);
        if (Ui.Get(_settings, "CoursewareSubjects") is IList<string> list) list.Add(name);
        SelectedSubject = subject;
        NewSubjectName = "";
    }

    public async Task UploadAsync()
    {
        if (Files.Count == 0)
        {
            StatusText = "请先拖拽或选择要上传的课件。";
            return;
        }
        // CoursewareService 未注册到 DI（由 AssistantService 内部 new），
        // 必须先从 AssistantService.Courseware 取，否则上传永远显示"服务尚未就绪"。
        var assistant = Ui.ResolveService("AiClassAssistant.Plugin.Services.AssistantService");
        var service = Ui.Get(assistant, "Courseware")
                      ?? Ui.ResolveService("AiClassAssistant.Plugin.Services.CoursewareService");
        if (service is null)
        {
            StatusText = "课件已加入列表；上传服务尚未就绪，请稍后重试。";
            return;
        }
        var subject = SelectedSubject?.Name ?? "";
        var method = service.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => m.Name == "SaveAsync" && m.GetParameters().Length >= 3 &&
                                 m.GetParameters()[1].ParameterType == typeof(string) &&
                                 m.GetParameters()[2].ParameterType == typeof(Stream));
        if (method is null)
        {
            StatusText = "课件服务暂不支持保存，请稍后重试。";
            return;
        }

        var count = 0;
        foreach (var file in Files.Where(f => !f.IsDone).ToArray())
        {
            try
            {
                file.Status = "上传中";
                await using var stream = File.OpenRead(file.Path);
                var args = method.GetParameters().Length == 4
                    ? new object[] { subject, file.Name, stream, CancellationToken.None }
                    : new object[] { subject, file.Name, stream };
                if (method.Invoke(service, args) is Task<string> task)
                {
                    await task.ConfigureAwait(true);
                }
                file.Progress = 100;
                file.Status = "已完成";
                count++;
            }
            catch (Exception ex)
            {
                file.Status = "失败：" + ex.Message;
            }
        }
        StatusText = count > 0 ? $"已保存 {count} 个课件，按科目「{subject}」自动分类。" : "没有成功上传的课件。";
    }
}

public sealed class SubjectItem
{
    public string Name { get; set; } = "";
}
