using System.ComponentModel;
using System.Text;
using System.Text.Json.Nodes;

namespace AiClassAssistant.Plugin.Configuration;

/// <summary>
/// 旧版 data/ 目录定位与访问。v4 插件配置存 PluginConfigFolder/Settings.json，
/// 但导出、录像、座位表、教材等用户数据继续沿用旧 data/ 结构，绝不删除用户数据。
/// </summary>
public static class LegacyData
{
    private static readonly object Gate = new();
    private static string? _root;

    /// <summary>旧数据根目录（data/）。可通过 <see cref="SetRoot"/> 显式指定。</summary>
    public static string Root
    {
        get
        {
            lock (Gate)
            {
                return _root ??= FindRoot();
            }
        }
    }

    /// <summary>显式设置数据根目录（供插件入口按 PluginConfigFolder 推断后调用）。</summary>
    public static void SetRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        lock (Gate)
        {
            _root = Path.GetFullPath(root!);
        }
    }

    /// <summary>获取 data/{name} 子目录并自动创建；非法名字回退为 logs。</summary>
    public static string Dir(string name)
    {
        string clean = (name ?? "").Replace('\\', '/').Split('/').LastOrDefault() ?? "";
        if (clean.Length == 0 || clean == "." || clean == "..")
        {
            clean = "logs";
        }

        string path = Path.Combine(Root, clean);
        try
        {
            Directory.CreateDirectory(path);
        }
        catch
        {
            // 只读环境：保持路径，写入时各自降级。
        }

        return path;
    }

    /// <summary>旧配置文件路径（可能不存在）。</summary>
    public static string LegacyConfigFile => Path.Combine(Root, "config", "config.json");

    /// <summary>
    /// 从当前目录 / 程序目录向上寻找已有 data/ 目录；找不到时退化为程序目录下的 data/。
    /// 优先选择含 config/config.json 的目录，确保老用户数据被复用。
    /// </summary>
    private static string FindRoot()
    {
        try
        {
            var candidates = new List<string>();
            AddAncestors(candidates, Directory.GetCurrentDirectory(), 10);
            AddAncestors(candidates, AppContext.BaseDirectory, 10);

            // 优先：已有旧配置文件的 data/
            foreach (string candidate in candidates)
            {
                string data = Path.Combine(candidate, "data");
                if (File.Exists(Path.Combine(data, "config", "config.json")))
                {
                    return data;
                }
            }

            // 其次：任意已存在的 data/
            foreach (string candidate in candidates)
            {
                string data = Path.Combine(candidate, "data");
                if (Directory.Exists(data))
                {
                    return data;
                }
            }

            // 再次：识别项目根（同时含 plugin/ 与 docs/），兼容源码目录运行。
            foreach (string candidate in candidates)
            {
                if (Directory.Exists(Path.Combine(candidate, "plugin"))
                    && Directory.Exists(Path.Combine(candidate, "docs")))
                {
                    return Path.Combine(candidate, "data");
                }
            }
        }
        catch
        {
            // 路径探测失败时走默认。
        }

        return Path.Combine(AppContext.BaseDirectory, "data");
    }

    private static void AddAncestors(List<string> target, string? start, int max)
    {
        string? dir = start;
        for (int i = 0; i < max && !string.IsNullOrEmpty(dir); i++, dir = Path.GetDirectoryName(dir))
        {
            if (!target.Contains(dir!, StringComparer.OrdinalIgnoreCase))
            {
                target.Add(dir!);
            }
        }
    }
}

/// <summary>插件设置（Plugin.cs 订阅 PropertyChanged 后自动保存）。</summary>
public sealed class PluginSettings : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set(ref string field, string value, string name)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    private void Set(ref bool field, bool value, string name)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    private void Set(ref int field, int value, string name)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    private void Set(ref double field, double value, string name)
    {
        if (field == value)
        {
            return;
        }

        field = value;
        OnPropertyChanged(name);
    }

    private void Set(ref List<string> field, List<string> value, string name)
    {
        field = value;
        OnPropertyChanged(name);
    }

    // ---------- 字段（默认值与需求 §配置一致） ----------

    private string _model = "qwen3:1.7b";
    private string _visionModel = "";
    private string _asrModel = "small";
    private bool _monitorEnabled = true;
    private bool _recordCamera = true;
    private bool _recordAudio = true;
    private bool _monitorAlwaysRecord;
    private int _retentionDays = 14;
    private int _overtimeCheckSeconds = 120;
    private double _overtimeScreenThreshold = 0.6;
    private double _overtimeSeatedRatio = 0.7;
    private int _dbSampleInterval = 1;
    private string _ollamaBaseUrl = "http://127.0.0.1:11434";
    private string _grade = "";
    private string _region = "";
    private string _school = "";
    private string _className = "";
    private bool _tunnelEnabled;
    private string _tunnelToken = "";
    private List<string> _coursewareSubjects = new();
    private string _teacherName = "";
    private int _screenAnalysisInterval = 30;
    private int _cameraIndex;
    /// <summary>
    /// 旧版 data/ 根目录（升级用户手动指定）。插件部署在 ClassIsland 目录下，
    /// 自动探测找不到项目工作区的旧数据，需用户在设置页指定路径。
    /// </summary>
    private string _legacyDataRoot = "";
    public string LegacyDataRoot
    {
        get => _legacyDataRoot;
        set => Set(ref _legacyDataRoot, value ?? "", nameof(LegacyDataRoot));
    }

    /// <summary>构造时尝试导入旧 data/config/config.json（只补默认值，不覆盖新配置）。</summary>
    public PluginSettings()
    {
        TryImportLegacy(force: false);
    }

    public string Model { get => _model; set => Set(ref _model, value ?? "", nameof(Model)); }
    public string VisionModel { get => _visionModel; set => Set(ref _visionModel, value ?? "", nameof(VisionModel)); }
    public string AsrModel { get => _asrModel; set => Set(ref _asrModel, value ?? "", nameof(AsrModel)); }
    public bool MonitorEnabled { get => _monitorEnabled; set => Set(ref _monitorEnabled, value, nameof(MonitorEnabled)); }
    public bool RecordCamera { get => _recordCamera; set => Set(ref _recordCamera, value, nameof(RecordCamera)); }
    public bool RecordAudio { get => _recordAudio; set => Set(ref _recordAudio, value, nameof(RecordAudio)); }
    public bool MonitorAlwaysRecord { get => _monitorAlwaysRecord; set => Set(ref _monitorAlwaysRecord, value, nameof(MonitorAlwaysRecord)); }
    public int RetentionDays { get => _retentionDays; set => Set(ref _retentionDays, value, nameof(RetentionDays)); }
    public int OvertimeCheckSeconds { get => _overtimeCheckSeconds; set => Set(ref _overtimeCheckSeconds, value, nameof(OvertimeCheckSeconds)); }
    public double OvertimeScreenThreshold { get => _overtimeScreenThreshold; set => Set(ref _overtimeScreenThreshold, value, nameof(OvertimeScreenThreshold)); }
    public double OvertimeSeatedRatio { get => _overtimeSeatedRatio; set => Set(ref _overtimeSeatedRatio, value, nameof(OvertimeSeatedRatio)); }
    public int DbSampleInterval { get => _dbSampleInterval; set => Set(ref _dbSampleInterval, value, nameof(DbSampleInterval)); }
    public string OllamaBaseUrl { get => _ollamaBaseUrl; set => Set(ref _ollamaBaseUrl, value ?? "", nameof(OllamaBaseUrl)); }
    public string Grade { get => _grade; set => Set(ref _grade, value ?? "", nameof(Grade)); }
    public string Region { get => _region; set => Set(ref _region, value ?? "", nameof(Region)); }
    public string School { get => _school; set => Set(ref _school, value ?? "", nameof(School)); }
    public string ClassName { get => _className; set => Set(ref _className, value ?? "", nameof(ClassName)); }
    public bool TunnelEnabled { get => _tunnelEnabled; set => Set(ref _tunnelEnabled, value, nameof(TunnelEnabled)); }
    public string TunnelToken { get => _tunnelToken; set => Set(ref _tunnelToken, value ?? "", nameof(TunnelToken)); }
    public List<string> CoursewareSubjects { get => _coursewareSubjects; set => Set(ref _coursewareSubjects, value ?? new(), nameof(CoursewareSubjects)); }
    public string TeacherName { get => _teacherName; set => Set(ref _teacherName, value ?? "", nameof(TeacherName)); }

    /// <summary>屏幕分析周期（秒），旧配置 screen_analysis_interval。</summary>
    public int ScreenAnalysisInterval { get => _screenAnalysisInterval; set => Set(ref _screenAnalysisInterval, value, nameof(ScreenAnalysisInterval)); }

    /// <summary>摄像头索引，旧配置 camera_index。</summary>
    public int CameraIndex { get => _cameraIndex; set => Set(ref _cameraIndex, value, nameof(CameraIndex)); }

    /// <summary>公开入口：按需再导入一次旧配置（force=true 时覆盖当前值）。</summary>
    public void ImportLegacyConfig(bool force = false) => TryImportLegacy(force);

    /// <summary>
    /// 读取旧 data/config/config.json 的 snake_case 键并映射到新属性；
    /// 只填当前仍为默认值的字段，避免覆盖 Settings.json 已有的用户选择；不删除用户数据。
    /// </summary>
    private void TryImportLegacy(bool force)
    {
        try
        {
            string file = LegacyData.LegacyConfigFile;
            if (!File.Exists(file))
            {
                return;
            }

            JsonNode? node = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8));
            if (node is not JsonObject obj)
            {
                return;
            }

            string Get(string key)
            {
                if (!obj.TryGetPropertyValue(key, out JsonNode? value) || value is null)
                {
                    return "";
                }

                return value.ToString();
            }

            bool GetBool(string key, bool fallback)
            {
                string text = Get(key);
                if (text.Length == 0)
                {
                    return fallback;
                }

                if (bool.TryParse(text, out bool b))
                {
                    return b;
                }

                if (int.TryParse(text, out int n))
                {
                    return n != 0;
                }

                return fallback;
            }

            int GetInt(string key, int fallback) =>
                int.TryParse(Get(key), out int n) ? n : fallback;

            double GetDouble(string key, double fallback) =>
                double.TryParse(Get(key), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : fallback;

            List<string> GetList(string key)
            {
                if (!obj.TryGetPropertyValue(key, out JsonNode? value) || value is not JsonArray array)
                {
                    return new List<string>();
                }

                var list = new List<string>();
                foreach (JsonNode? item in array)
                {
                    if (item is not null)
                    {
                        list.Add(item.ToString());
                    }
                }

                return list;
            }

            // 字符串：仅在默认值（空串 / 默认模型）时导入。
            if (force || _model == "qwen3:1.7b")
            {
                string v = Get("model");
                if (v.Length > 0)
                {
                    _model = v;
                }
            }

            if (force || _visionModel.Length == 0) _visionModel = Get("vision_model");
            if (force || _asrModel == "small")
            {
                string v = Get("asr_model");
                if (v.Length > 0)
                {
                    _asrModel = v;
                }
            }

            if (force || _ollamaBaseUrl == "http://127.0.0.1:11434")
            {
                string v = Get("ollama_base_url");
                if (v.Length > 0)
                {
                    _ollamaBaseUrl = v;
                }
            }

            if (force || _grade.Length == 0) _grade = Get("grade");
            if (force || _region.Length == 0) _region = Get("region");
            if (force || _school.Length == 0) _school = Get("school");
            if (force || _className.Length == 0) _className = Get("class_name");
            if (force || _tunnelToken.Length == 0) _tunnelToken = Get("tunnel_token");
            if (force || _teacherName.Length == 0) _teacherName = Get("teacher_name");

            if (force || !_monitorEnabled) _monitorEnabled = GetBool("monitor_enabled", _monitorEnabled);
            if (force || !_recordCamera) _recordCamera = GetBool("record_camera", _recordCamera);
            if (force || !_recordAudio) _recordAudio = GetBool("record_audio", _recordAudio);
            if (force || !_monitorAlwaysRecord) _monitorAlwaysRecord = GetBool("monitor_always_record", _monitorAlwaysRecord);
            if (force || !_tunnelEnabled) _tunnelEnabled = GetBool("tunnel_enabled", _tunnelEnabled);

            if (force || _retentionDays == 14) _retentionDays = GetInt("retention_days", _retentionDays);
            if (force || _overtimeCheckSeconds == 120) _overtimeCheckSeconds = GetInt("overtime_check_seconds", _overtimeCheckSeconds);
            if (force || Math.Abs(_overtimeScreenThreshold - 0.6) < 1e-9)
                _overtimeScreenThreshold = GetDouble("overtime_screen_threshold", _overtimeScreenThreshold);
            if (force || Math.Abs(_overtimeSeatedRatio - 0.7) < 1e-9)
                _overtimeSeatedRatio = GetDouble("overtime_seated_ratio", _overtimeSeatedRatio);
            if (force || _dbSampleInterval == 1) _dbSampleInterval = GetInt("db_sample_interval", _dbSampleInterval);
            if (force || _screenAnalysisInterval == 30) _screenAnalysisInterval = GetInt("screen_analysis_interval", _screenAnalysisInterval);
            if (force || _cameraIndex == 0) _cameraIndex = GetInt("camera_index", _cameraIndex);

            if (force || _coursewareSubjects.Count == 0)
            {
                List<string> subjects = GetList("courseware_subjects");
                if (subjects.Count > 0)
                {
                    _coursewareSubjects = subjects;
                }
            }
        }
        catch
        {
            // 旧配置损坏 / 无权限：保持默认值，绝不阻断启动。
        }
    }
}
