using AiClassAssistant.Plugin.Configuration;
using AiClassAssistant.Plugin.Models;

namespace AiClassAssistant.Plugin.Services;

/// <summary>
/// 课堂状态机：上课 → 会话开始；课间 Breaking → 观察窗口（每个 tick 持续采样屏幕与就座率）；
/// 窗口结束才判定拖堂并收尾。换座检测接 SeatmapService。
/// </summary>
public sealed class SessionManager : IDisposable
{
    private const int SeatSampleSeconds = 30;

    private readonly PluginSettings _settings;
    private readonly SeatmapService _seatmap;
    private readonly PrivacyService _privacy;
    private readonly object _gate = new();

    private readonly Action<DbSample> _audioDbHandler;
    private readonly Action<AsrSegment> _audioAsrHandler;

    private System.Threading.Timer? _tickTimer;
    private IScreenAnalyzer? _screen;
    private ICameraMonitor? _camera;
    private IAudioMonitor? _audio;
    private Func<IEnumerable<(string faceId, string seat)>>? _observationProvider;
    private Action<IEnumerable<(string faceId, string seat)>>? _observationCallback;
    private bool _audioEventsAttached;
    private bool _started;

    private LessonState _state = LessonState.None;
    private Session? _session;
    private DateTime _breakStartUtc;
    private bool _observing;
    private int _tickCount;
    private int _overtimeHits;
    private DateTime _lastSeatSampleUtc;

    public SessionManager(PluginSettings settings)
    {
        _settings = settings;
        _seatmap = new SeatmapService(settings);
        _privacy = new PrivacyService(settings);
        _audioDbHandler = HandleDbSample;
        _audioAsrHandler = HandleAsrSegment;
    }

    /// <summary>当前会话（已结束为 null）。</summary>
    public Session? CurrentSession
    {
        get { lock (_gate) { return _session; } }
    }

    /// <summary>当前课表状态。</summary>
    public LessonState State
    {
        get { lock (_gate) { return _state; } }
    }

    /// <summary>是否处于拖堂观察窗口。</summary>
    public bool IsObserving
    {
        get { lock (_gate) { return _observing; } }
    }

    /// <summary>座位表服务（UI 可直接读取）。</summary>
    public SeatmapService Seatmap => _seatmap;

    public event Action<Session>? SessionStarted;
    public event Action<Session>? SessionEnded;
    public event Action<Session>? SessionOvertime;

    /// <summary>启动 1 秒 tick（供观察窗口持续采样）。</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            _tickTimer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        }
        catch
        {
            _tickTimer = null;
        }
    }

    /// <summary>停止 tick；若有活动会话则正常收尾。</summary>
    public void Stop()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        DetachAudioEvents();
        _tickTimer?.Dispose();
        _tickTimer = null;

        Session? pending = null;
        bool overtime = false;
        lock (_gate)
        {
            if (_session is not null)
            {
                pending = _session;
                overtime = _session.OvertimeDetected;
                _session = null;
                _observing = false;
            }
        }

        if (pending is not null)
        {
            EndSessionSideEffects(pending, overtime);
        }
    }

    /// <summary>注入感知实现（构造失败可传 null，状态机照常运行）。</summary>
    public void AttachPerception(IScreenAnalyzer? screen, ICameraMonitor? camera, IAudioMonitor? audio)
    {
        _screen = screen;
        _camera = camera;
        _audio = audio;
        AttachAudioEvents();
    }

    /// <summary>注入换座观察提供者（拉模式）。</summary>
    public void SetObservationProvider(Func<IEnumerable<(string faceId, string seat)>>? provider) =>
        _observationProvider = provider;

    /// <summary>注入换座观察回调（推模式）。</summary>
    public void SetObservationCallback(Action<IEnumerable<(string faceId, string seat)>>? callback) =>
        _observationCallback = callback;

    /// <summary>外部直接推送观察（等价于相机采集结果）。</summary>
    public void PushObservations(IEnumerable<(string faceId, string seat)>? observations)
    {
        if (observations is null)
        {
            return;
        }

        ApplyObservations(observations.ToList());
    }

    /// <summary>处理课表状态变化（由 AssistantService 订阅 ClassIsland 事件后调用）。</summary>
    public void HandleState(LessonState state, LessonInfo? lesson)
    {
        Session? toStart = null;
        Session? toEnd = null;
        bool overtime = false;

        lock (_gate)
        {
            _state = state;
            switch (state)
            {
                case LessonState.OnClass:
                    if (_session is { IsActive: true } && _observing)
                    {
                        // 下一节课已经开始（连堂）：观察窗口被新课打断。
                        // 不能直接用 OvertimeDetected（此时窗口未结束仍为 false），
                        // 必须按已采集的 tick 先做一次判定，否则连堂的拖堂永远判不出来。
                        FinalizeOvertimeIfObserving(_session);
                        toEnd = _session;
                        overtime = _session.OvertimeDetected;
                        _session = null;
                        _observing = false;
                    }

                    if (_session is null || !_session.IsActive)
                    {
                        toStart = CreateSession(lesson);
                        _session = toStart;
                        _observing = false;
                        _tickCount = 0;
                        _overtimeHits = 0;
                        _lastSeatSampleUtc = DateTime.UtcNow;
                    }
                    else if (lesson is not null)
                    {
                        UpdateLesson(_session.Lesson, lesson);
                    }

                    break;

                case LessonState.Breaking:
                    // 关键：Breaking 只开启观察窗口，不在这里结束会话；每个 tick 持续采样。
                    if (_session is { IsActive: true } && !_observing)
                    {
                        _observing = true;
                        _breakStartUtc = DateTime.UtcNow;
                        _tickCount = 0;
                        _overtimeHits = 0;
                    }

                    break;

                case LessonState.AfterSchool:
                case LessonState.None:
                    // 窗口未结束时继续由 tick 采样，窗口结束才判定拖堂并收尾。
                    if (_session is { IsActive: true } && !_observing)
                    {
                        toEnd = _session;
                        overtime = _session.OvertimeDetected;
                        _session = null;
                    }

                    break;
            }
        }

        if (toEnd is not null)
        {
            EndSessionSideEffects(toEnd, overtime);
        }

        if (toStart is not null)
        {
            StartSessionSideEffects(toStart);
        }
    }

    /// <summary>追加分贝采样。</summary>
    public void HandleDbSample(DbSample? sample)
    {
        if (sample is null)
        {
            return;
        }

        lock (_gate)
        {
            _session?.DbSamples.Add(sample);
        }
    }

    /// <summary>追加语音转写片段。</summary>
    public void HandleAsrSegment(AsrSegment? segment)
    {
        if (segment is null)
        {
            return;
        }

        lock (_gate)
        {
            _session?.AsrSegments.Add(segment);
        }
    }

    /// <summary>追加摄像头切片路径。</summary>
    public void HandleCameraSegment(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        lock (_gate)
        {
            _session?.CameraSegments.Add(path!);
        }
    }

    /// <summary>记录录音文件。</summary>
    public void SetAudioFile(string? path)
    {
        lock (_gate)
        {
            if (_session is not null)
            {
                _session.AudioFile = path;
            }
        }
    }

    /// <summary>
    /// 每秒 tick：Breaking 时强制屏幕采样 + 读就座率，观察窗口结束后判定拖堂并收尾；
    /// 上课中每 30 秒采集一次换座观察。
    /// </summary>
    public void Tick()
    {
        Session? finalize = null;
        bool overtime = false;
        bool sampleSeats = false;

        lock (_gate)
        {
            Session? active = _session;
            if (active is not { IsActive: true })
            {
                return;
            }

            if (_state == LessonState.OnClass
                && (DateTime.UtcNow - _lastSeatSampleUtc).TotalSeconds >= SeatSampleSeconds)
            {
                sampleSeats = true;
                _lastSeatSampleUtc = DateTime.UtcNow;
            }

        if (_observing)
        {
            SampleObservationTick();

            int windowSeconds = Math.Max(1, _settings.OvertimeCheckSeconds);
            if ((DateTime.UtcNow - _breakStartUtc).TotalSeconds >= windowSeconds)
            {
                // 观察窗口结束后才写 OvertimeDetected，不能提前判定。
                FinalizeOvertimeIfObserving(active);
                overtime = active.OvertimeDetected;
                finalize = active;
                _session = null;
                _observing = false;
                sampleSeats = true;
            }
        }
        }

        if (sampleSeats)
        {
            CollectAndApplyObservations();
        }

        if (finalize is not null)
        {
            EndSessionSideEffects(finalize, overtime);
        }
    }

    /// <summary>
    /// 在观察窗口内采样一次：强制屏幕采样 + 读就座率，累计命中数。
    /// 供 Tick 与连堂强制收尾共用，保证判定口径一致。
    /// </summary>
    private void SampleObservationTick()
    {
        double screenRatio = 0.0;
        double seatedRatio = 0.0;
        try
        {
            _screen?.ForceSample();
            screenRatio = _screen?.ActivityRatio ?? 0.0;
        }
        catch
        {
            // 屏幕采集失败按 0 处理。
        }

        try
        {
            seatedRatio = _camera?.SeatedRatio ?? 0.0;
        }
        catch
        {
            // 摄像头采集失败按 0 处理。
        }

        double screenThreshold = _settings.OvertimeScreenThreshold;
        double seatedThreshold = _settings.OvertimeSeatedRatio;
        _tickCount++;
        if (screenRatio >= screenThreshold && seatedRatio >= seatedThreshold)
        {
            _overtimeHits++;
        }
    }

    /// <summary>
    /// 按当前已采集的 tick 判定拖堂并写入会话。用于观察窗口自然结束，
    /// 以及连堂时被下一节课打断的强制收尾（避免采样数据丢失）。
    /// </summary>
    private void FinalizeOvertimeIfObserving(Session session)
    {
        if (!_observing)
        {
            return;
        }

        // 窗口被打断时先补采一次，让判定至少有样本。
        if (_tickCount == 0)
        {
            SampleObservationTick();
        }

        session.OvertimeDetected = _tickCount > 0 && (double)_overtimeHits / _tickCount >= 0.5;
        _observing = false;
    }

    public void Dispose()
    {
        Stop();
        DetachAudioEvents();
        GC.SuppressFinalize(this);
    }

    private static Session CreateSession(LessonInfo? lesson)
    {
        var info = new LessonInfo();
        if (lesson is not null)
        {
            UpdateLesson(info, lesson);
        }

        LessonType type = info.Type != LessonType.New ? info.Type : LessonTypeUtil.Of(info.Subject);
        info.Type = type;

        return new Session
        {
            Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6],
            Lesson = info,
            StartTime = DateTime.Now
        };
    }

    private static void UpdateLesson(LessonInfo target, LessonInfo source)
    {
        if (!string.IsNullOrWhiteSpace(source.Subject))
        {
            target.Subject = source.Subject;
        }

        if (!string.IsNullOrWhiteSpace(source.ClassName))
        {
            target.ClassName = source.ClassName;
        }

        if (!string.IsNullOrWhiteSpace(source.Start))
        {
            target.Start = source.Start;
        }

        if (!string.IsNullOrWhiteSpace(source.End))
        {
            target.End = source.End;
        }

        target.Index = source.Index;
        if (source.Type != LessonType.New)
        {
            target.Type = source.Type;
        }
    }

    private void StartSessionSideEffects(Session session)
    {
        // 开始上课前先关闭旧 WAV/AVI 句柄，避免旧文件头损坏。
        if (_privacy.ShouldWriteMedia(session))
        {
            TryCloseWriters();
            try
            {
                _audio?.StartRecording(session);
            }
            catch
            {
                // 感知层异常不影响状态机。
            }

            try
            {
                _camera?.StartRecording(session);
            }
            catch
            {
                // 同上。
            }
        }
        else
        {
            TryCloseWriters();
        }

        SessionStarted?.Invoke(session);
    }

    private void EndSessionSideEffects(Session session, bool overtime)
    {
        session.EndTime = DateTime.Now;
        try
        {
            _audio?.StopRecording(session);
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _camera?.StopRecording(session);
        }
        catch
        {
            // 忽略。
        }

        // 无会话时不写任何媒体：立即关闭自动写入句柄，但不误伤正在进行的录像。
        if (!_privacy.ShouldWriteMedia(null))
        {
            TryCloseWriters();
        }

        CollectAndApplyObservations();

        SessionEnded?.Invoke(session);
        if (overtime)
        {
            SessionOvertime?.Invoke(session);
        }
    }

    private void TryCloseWriters()
    {
        try
        {
            _audio?.CloseAutoWriters();
        }
        catch
        {
            // 忽略。
        }

        try
        {
            _camera?.CloseAutoWriters();
        }
        catch
        {
            // 忽略。
        }
    }

    private void AttachAudioEvents()
    {
        if (_audio is null || _audioEventsAttached)
        {
            return;
        }

        try
        {
            _audio.DbSampled += _audioDbHandler;
            _audio.AsrSegmented += _audioAsrHandler;
            _audioEventsAttached = true;
        }
        catch
        {
            // 忽略。
        }
    }

    private void DetachAudioEvents()
    {
        if (_audio is null || !_audioEventsAttached)
        {
            return;
        }

        try
        {
            _audio.DbSampled -= _audioDbHandler;
            _audio.AsrSegmented -= _audioAsrHandler;
        }
        catch
        {
            // 忽略。
        }

        _audioEventsAttached = false;
    }

    private void CollectAndApplyObservations()
    {
        IEnumerable<(string faceId, string seat)>? observations = null;
        if (_observationProvider is not null)
        {
            try
            {
                observations = _observationProvider();
            }
            catch
            {
                // 忽略。
            }
        }

        if (observations is null && _camera is not null)
        {
            try
            {
                observations = _camera.CollectObservations();
            }
            catch
            {
                // 忽略。
            }
        }

        if (observations is null)
        {
            return;
        }

        ApplyObservations(observations.ToList());
    }

    private void ApplyObservations(List<(string faceId, string seat)> observations)
    {
        if (observations.Count == 0)
        {
            return;
        }

        try
        {
            if (_seatmap.UpdateFromObservations(observations))
            {
                _seatmap.ExportMarkdown();
            }
        }
        catch
        {
            // 座位表更新失败不影响主流程。
        }

        try
        {
            _observationCallback?.Invoke(observations);
        }
        catch
        {
            // 回调异常不影响主流程。
        }
    }
}
