using System.ComponentModel;
using AiClassAssistant.Plugin.Configuration;
using AiClassAssistant.Plugin.Models;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;
using Microsoft.Extensions.Logging;

namespace AiClassAssistant.Plugin.Services;

/// <summary>
/// 插件业务总控：订阅 ClassIsland 课表事件 → 驱动会话状态机 → 感知 → 总结导出。
/// 暴露给 UI 层的只读属性全部从这里读取；所有外部失败优雅降级。
/// </summary>
public sealed class AssistantService : IDisposable, INotifyPropertyChanged
{
    /// <summary>UI 绑定用：状态/会话/分贝相关属性变化时触发。</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>实时分贝采样（由音频监控转发，UI 可订阅刷新图表）。</summary>
    public event Action<DbSample>? DbSampled;

    /// <summary>
    /// 统一切到 UI 线程触发 PropertyChanged：会话收尾在后台任务里执行，
    /// Avalonia 绑定不支持跨线程更新，必须在 UI 线程发布。
    /// </summary>
    private void Notify(string name)
    {
        void Raise() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(Raise);
        }
        catch
        {
            // 无 UI 线程（无头/测试场景）：直接触发。
            Raise();
        }
    }

    private void NotifySessionState()
    {
        Notify(nameof(CurrentSession));
        Notify(nameof(State));
        Notify(nameof(AverageDb));
        Notify(nameof(IsOvertime));
    }

    private void ForwardDbSample(DbSample sample) => DbSampled?.Invoke(sample);

    private readonly PluginSettings _settings;
    private readonly ILessonsService _lessons;
    private readonly SessionManager _sessions;
    private readonly SummaryPipeline _pipeline;
    private readonly Exporter _exporter;
    private readonly OllamaClient _ollama;
    private readonly ILogger<AssistantService> _logger;

    private AudioMonitor? _audio;
    private CameraMonitor? _camera;
    private ScreenAnalyzer? _screen;
    private TunnelService? _tunnel;
    private TextbookService? _textbook;
    private CoursewareService? _courseware;

    private TimeState _lastPolledState = TimeState.None;
    private bool _started;
    private bool _disposed;
    private bool _dbForwardingAttached;

    public AssistantService(
        PluginSettings settings,
        ILessonsService lessons,
        SessionManager sessions,
        SummaryPipeline pipeline,
        Exporter exporter,
        OllamaClient ollama,
        ILogger<AssistantService> logger)
    {
        _settings = settings;
        _lessons = lessons;
        _sessions = sessions;
        _pipeline = pipeline;
        _exporter = exporter;
        _ollama = ollama;
        _logger = logger;

        // 辅助服务独立构造（Plugin.cs 只注册了 6 个核心类型），失败不影响主流程。
        try
        {
            _tunnel = new TunnelService(settings);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 隧道服务初始化失败");
        }

        try
        {
            _textbook = new TextbookService(settings, ollama);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 教材服务初始化失败");
        }

        try
        {
            _courseware = new CoursewareService(settings);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 课件服务初始化失败");
        }
    }

    // ---------- UI 只读属性 ----------

    /// <summary>当前活动会话（无课则为 null）。</summary>
    public Session? CurrentSession => _sessions.CurrentSession;

    /// <summary>
    /// 最近一次生成成功的总结文档。SummaryWindow 优先读它，
    /// 避免「生成总结」按钮产出的 AI 结果只进导出文件、窗口却显示模板兜底内容。
    /// </summary>
    public SummaryDoc? LastSummary { get; private set; }

    /// <summary>当前课表状态。</summary>
    public LessonState State => _sessions.State;

    /// <summary>当前会话平均分贝（无数据为 0）。</summary>
    public double AverageDb
    {
        get
        {
            List<DbSample> samples = CurrentSession?.DbSamples ?? new List<DbSample>();
            return samples.Count == 0 ? 0 : Math.Round(samples.Average(s => s.Db), 1);
        }
    }

    /// <summary>最近 N 个分贝采样（优先会话数据，否则取实时环形缓冲）。</summary>
    public List<double> RecentDb(int count)
    {
        int n = Math.Max(0, count);
        if (n == 0)
        {
            return new List<double>();
        }

        List<DbSample> samples = CurrentSession?.DbSamples ?? new List<DbSample>();
        if (samples.Count > 0)
        {
            return samples.TakeLast(n).Select(s => s.Db).ToList();
        }

        try
        {
            return _audio?.RecentSamples(n) ?? new List<double>();
        }
        catch
        {
            return new List<double>();
        }
    }

    /// <summary>今日课表（由 ClassIsland 当前课表转换）。</summary>
    public IReadOnlyList<LessonInfo> TodaySchedule
    {
        get
        {
            try
            {
                var plan = _lessons.CurrentClassPlan;
                if (plan is null || plan.Classes is null)
                {
                    return Array.Empty<LessonInfo>();
                }

                var layouts = plan.TimeLayout?.Layouts;
                var result = new List<LessonInfo>();
                int index = 0;
                foreach (ClassInfo classInfo in plan.Classes)
                {
                    if (!classInfo.IsEnabled || classInfo.IsEmpty)
                    {
                        index++;
                        continue;
                    }

                    TimeSpan start = TimeSpan.Zero;
                    TimeSpan end = TimeSpan.Zero;
                    if (layouts is not null && classInfo.Index >= 0 && classInfo.Index < layouts.Count)
                    {
                        start = layouts[classInfo.Index].StartTime;
                        end = layouts[classInfo.Index].EndTime;
                    }

                    string subject = ResolveSubject(classInfo, index);
                    result.Add(new LessonInfo
                    {
                        Subject = subject,
                        ClassName = _settings.ClassName,
                        Start = start == TimeSpan.Zero ? "" : start.ToString(@"hh\:mm"),
                        End = end == TimeSpan.Zero ? "" : end.ToString(@"hh\:mm"),
                        Index = index,
                        Type = LessonTypeUtil.Of(subject)
                    });
                    index++;
                }

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[AI课堂助手] 读取今日课表失败");
                return Array.Empty<LessonInfo>();
            }
        }
    }

    /// <summary>是否判定拖堂。</summary>
    public bool IsOvertime => CurrentSession?.OvertimeDetected ?? false;

    /// <summary>当前主力模型名。</summary>
    public string ModelName => _settings.Model;

    /// <summary>监控是否开启。</summary>
    public bool MonitoringEnabled => _settings.MonitorEnabled;

    /// <summary>隧道是否已连接。</summary>
    public bool TunnelConnected => _tunnel?.IsConnected ?? false;

    /// <summary>会话状态机（座位表、采样入口）。</summary>
    public SessionManager Sessions => _sessions;

    /// <summary>座位表服务。</summary>
    public SeatmapService Seatmap => _sessions.Seatmap;

    /// <summary>导出服务（UI 可列出导出文件）。</summary>
    public Exporter Exporter => _exporter;

    /// <summary>隧道服务（可能初始化失败）。</summary>
    public TunnelService? Tunnel => _tunnel;

    /// <summary>教材服务（可能初始化失败）。</summary>
    public TextbookService? Textbook => _textbook;

    /// <summary>课件服务（可能初始化失败）。</summary>
    public CoursewareService? Courseware => _courseware;

    /// <summary>音频/摄像头设备状态（诊断用）。</summary>
    public string AudioStatus => _audio?.DeviceStatus ?? "未启用";
    public string CameraStatus => _camera?.DeviceStatus ?? "未启用";
    public string ScreenStatus => _screen?.DeviceStatus ?? "未启用";

    // ---------- 生命周期 ----------

    /// <summary>
    /// 启动：订阅课表事件并启动感知。
    /// SDK 2.1.0.1 的 ILessonsService 已提供 OnClass / OnBreakingTime / OnAfterSchool /
    /// CurrentTimeStateChanged，这里同时订阅 PostMainTimerTicked 做状态变化兜底轮询，
    /// 防止个别版本事件未触发导致会话永不开始。
    /// </summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        try
        {
            _lessons.OnClass += OnClass;
            _lessons.OnBreakingTime += OnBreakingTime;
            _lessons.OnAfterSchool += OnAfterSchool;
            _lessons.CurrentTimeStateChanged += OnTimeStateChanged;
            _lessons.PostMainTimerTicked += OnPostMainTimerTicked;
            _lastPolledState = _lessons.CurrentState;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 订阅课表事件失败，改用轮询兜底");
        }

        _sessions.SessionStarted += OnSessionStarted;
        _sessions.SessionEnded += OnSessionEnded;
        _sessions.SessionOvertime += OnSessionOvertime;
        _sessions.Start();

        StartPerception();

        if (_settings.TunnelEnabled)
        {
            try
            {
                _tunnel?.Start();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[AI课堂助手] 隧道启动失败");
            }
        }

        _logger.LogInformation("[AI课堂助手] 已启动，当前状态：{State}", _lastPolledState);
    }

    /// <summary>停机：停止感知、结束会话并触发总结导出、取消事件订阅。</summary>
    public void Shutdown()
    {
        if (!_started || _disposed)
        {
            return;
        }

        _started = false;
        try
        {
            _lessons.OnClass -= OnClass;
            _lessons.OnBreakingTime -= OnBreakingTime;
            _lessons.OnAfterSchool -= OnAfterSchool;
            _lessons.CurrentTimeStateChanged -= OnTimeStateChanged;
            _lessons.PostMainTimerTicked -= OnPostMainTimerTicked;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 取消课表事件订阅失败");
        }

        _sessions.SessionStarted -= OnSessionStarted;
        _sessions.SessionEnded -= OnSessionEnded;
        _sessions.SessionOvertime -= OnSessionOvertime;
        _sessions.Stop();

        StopPerception();

        try
        {
            _tunnel?.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 隧道停止失败");
        }

        try
        {
            _exporter.Cleanup();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 录像清理失败");
        }

        _logger.LogInformation("[AI课堂助手] 已停止");
    }

    // ---------- UI 主动操作 ----------

    /// <summary>立即为当前会话生成总结并导出（供「生成总结」按钮调用）。</summary>
    public async Task<SummaryDoc?> GenerateSummaryNow(CancellationToken ct = default)
    {
        Session? session = CurrentSession;
        if (session is null)
        {
            return null;
        }

        try
        {
            SummaryDoc doc = await _pipeline.GenerateAsync(session, ct).ConfigureAwait(false);
            LastSummary = doc;
            _exporter.ExportSession(session, doc);
            return doc;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 总结生成失败，改用模板兜底");
            SummaryDoc fallback = _pipeline.GenerateFallback(session);
            LastSummary = fallback;
            _exporter.ExportSession(session, fallback);
            return fallback;
        }
    }

    /// <summary>立即导出当前会话已有产物（供「导出」按钮调用）。</summary>
    public IReadOnlyList<string> ExportNow()
    {
        Session? session = CurrentSession;
        return session is null ? Array.Empty<string>() : _exporter.ExportSession(session);
    }

    /// <summary>列出 Ollama 已安装模型（供设置页下拉）。</summary>
    public async Task<List<ModelInfo>> ListModelsAsync() => await _ollama.ListModelsAsync().ConfigureAwait(false);

    /// <summary>设置页改动配置后调用：同步 Ollama 地址、开关监控与隧道。</summary>
    public void RefreshSettings()
    {
        try
        {
            _ollama.SetBaseUrl(_settings.OllamaBaseUrl);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 同步 Ollama 地址失败");
        }

        if (_settings.MonitorEnabled)
        {
            StartPerception();
        }
        else
        {
            StopPerception();
        }

        try
        {
            if (_settings.TunnelEnabled)
            {
                _tunnel?.Start();
            }
            else
            {
                _tunnel?.Stop();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 同步隧道状态失败");
        }

        Notify(nameof(MonitoringEnabled));
        Notify(nameof(TunnelConnected));
        Notify(nameof(ModelName));
    }

    // ---------- 课表事件 ----------

    private void OnClass(object? sender, EventArgs e) => HandleState(LessonState.OnClass);

    private void OnBreakingTime(object? sender, EventArgs e) => HandleState(LessonState.Breaking);

    private void OnAfterSchool(object? sender, EventArgs e) => HandleState(LessonState.AfterSchool);

    private void OnTimeStateChanged(object? sender, EventArgs e)
    {
        try
        {
            HandleState(Map(_lessons.CurrentState));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 处理课表状态变化失败");
        }
    }

    /// <summary>兜底轮询：状态真正变化时才推给状态机，避免重复调用。</summary>
    private void OnPostMainTimerTicked(object? sender, EventArgs e)
    {
        try
        {
            TimeState current = _lessons.CurrentState;
            if (current == _lastPolledState)
            {
                return;
            }

            _lastPolledState = current;
            HandleState(Map(current));
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 轮询课表状态失败");
        }
    }

    private static LessonState Map(TimeState state) => state switch
    {
        TimeState.OnClass => LessonState.OnClass,
        TimeState.Breaking => LessonState.Breaking,
        TimeState.AfterSchool => LessonState.AfterSchool,
        _ => LessonState.None
    };

    private void HandleState(LessonState state)
    {
        LessonInfo? lesson = state == LessonState.OnClass ? BuildCurrentLesson() : null;
        _sessions.HandleState(state, lesson);
        NotifySessionState();
    }

    private LessonInfo BuildCurrentLesson()
    {
        var item = _lessons.CurrentTimeLayoutItem;
        string subject = _lessons.CurrentSubject?.Name ?? "";
        return new LessonInfo
        {
            Subject = subject,
            ClassName = _settings.ClassName,
            Start = item is null ? "" : FormatTime(item.StartTime),
            End = item is null ? "" : FormatTime(item.EndTime),
            Index = _lessons.CurrentSelectedIndex,
            Type = LessonTypeUtil.Of(subject)
        };
    }

    private static string FormatTime(TimeSpan value) =>
        value == TimeSpan.Zero ? "" : value.ToString(@"hh\:mm");

    private string ResolveSubject(ClassInfo classInfo, int index)
    {
        try
        {
            int current = _lessons.CurrentSelectedIndex;
            if (index == current)
            {
                return _lessons.CurrentSubject?.Name ?? "";
            }

            if (index == current + 1)
            {
                return _lessons.NextClassSubject?.Name ?? "";
            }
        }
        catch
        {
            // 课表服务未就绪：使用占位名。
        }

        return $"第{index + 1}节";
    }

    // ---------- 会话事件 ----------

    private void OnSessionStarted(Session session)
    {
        // 会话开始时确保新 WAV/AVI 句柄就绪（SessionManager 已处理）。
        _logger.LogInformation("[AI课堂助手] 会话开始：{Id} {Subject}", session.Id, session.Lesson.Subject);
        NotifySessionState();
    }

    private void OnSessionEnded(Session session)
    {
        // 异步生成并导出，绝不阻塞 ClassIsland 的课表事件线程。
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                SummaryDoc doc = await _pipeline.GenerateAsync(session, cts.Token).ConfigureAwait(false);
                LastSummary = doc;
                IReadOnlyList<string> files = _exporter.ExportSession(session, doc);
                _exporter.Cleanup();
                _logger.LogInformation(
                    "[AI课堂助手] 会话结束：{Id}，导出 {Count} 个文件", session.Id, files.Count);
                NotifySessionState();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[AI课堂助手] 会话收尾失败：{Id}", session.Id);
            }
        });
    }

    private void OnSessionOvertime(Session session)
    {
        _logger.LogInformation("[AI课堂助手] 判定拖堂：{Id}", session.Id);
        Notify(nameof(IsOvertime));
    }

    // ---------- 感知启停 ----------

    private void StartPerception()
    {
        if (_disposed || !_settings.MonitorEnabled)
        {
            return;
        }

        try
        {
            _audio ??= new AudioMonitor(_settings);
            _audio.Start();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 麦克风启动失败，已降级为无音频监控");
        }

        try
        {
            _camera ??= new CameraMonitor(_settings);
            _camera.Start();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 摄像头启动失败，已降级为无视频监控");
        }

        try
        {
            _screen ??= new ScreenAnalyzer(_settings);
            _screen.Start();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[AI课堂助手] 屏幕分析启动失败，已降级为无屏幕采样");
        }

        _sessions.AttachPerception(_screen, _camera, _audio);
        _sessions.SetObservationProvider(() => _camera?.CollectObservations() ?? new List<(string, string)>());

        if (_audio is not null && !_dbForwardingAttached)
        {
            try
            {
                _audio.DbSampled += ForwardDbSample;
                _dbForwardingAttached = true;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[AI课堂助手] 订阅实时分贝失败");
            }
        }
    }

    private void StopPerception()
    {
        try
        {
            _audio?.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 麦克风停止失败");
        }

        try
        {
            _camera?.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 摄像头停止失败");
        }

        try
        {
            _screen?.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[AI课堂助手] 屏幕分析停止失败");
        }

        if (_audio is not null && _dbForwardingAttached)
        {
            try
            {
                _audio.DbSampled -= ForwardDbSample;
            }
            catch
            {
                // 忽略。
            }

            _dbForwardingAttached = false;
        }

        _sessions.AttachPerception(null, null, null);
        _sessions.SetObservationProvider(null);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Shutdown();
        _disposed = true;

        try
        {
            _sessions.Dispose();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _audio?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _camera?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _screen?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _tunnel?.Dispose();
        }
        catch
        {
            // 忽略。
        }

        GC.SuppressFinalize(this);
    }
}
