using AiClassAssistant.Plugin.Configuration;
using AiClassAssistant.Plugin.Models;

namespace AiClassAssistant.Plugin.Services;

/// <summary>音频监控契约（插件内感知层与状态机解耦）。</summary>
public interface IAudioMonitor : IDisposable
{
    void Start();
    void Stop();
    double CurrentDb { get; }
    List<double> RecentSamples(int count);
    void StartRecording(Session session);
    void StopRecording(Session session);
    void CloseAutoWriters();
    event Action<DbSample>? DbSampled;
    event Action<AsrSegment>? AsrSegmented;
}

/// <summary>摄像头监控契约（共享采集，不独占）。</summary>
public interface ICameraMonitor : IDisposable
{
    void Start();
    void Stop();
    void StartRecording(Session session);
    void StopRecording(Session session);
    void CloseAutoWriters();
    int FaceCount { get; }
    double SeatedRatio { get; }
    List<(string faceId, string seat)> CollectObservations();
}

/// <summary>屏幕分析契约（只实时分析，不存档）。</summary>
public interface IScreenAnalyzer : IDisposable
{
    void Start();
    void Stop();
    double ActivityRatio { get; }
    void ForceSample();
}

/// <summary>隐私策略：monitor_alwaysRecord=false 时无人上课不写任何媒体文件。</summary>
public sealed class PrivacyService
{
    private readonly PluginSettings _settings;

    public PrivacyService(PluginSettings settings)
    {
        _settings = settings;
    }

    /// <summary>是否始终录制（开机录制模式）。</summary>
    public bool AlwaysRecord => _settings.MonitorAlwaysRecord && _settings.MonitorEnabled;

    /// <summary>是否允许为当前会话落盘媒体。</summary>
    public bool ShouldWriteMedia(Session? session)
    {
        if (AlwaysRecord)
        {
            return true;
        }

        return session is { IsActive: true };
    }

    /// <summary>带课表状态的严格判定：无人上课（无会话且非上课/课间）不落盘。</summary>
    public bool ShouldWriteMedia(Session? session, LessonState state)
    {
        if (AlwaysRecord)
        {
            return true;
        }

        if (session is not { IsActive: true })
        {
            return false;
        }

        return state is LessonState.OnClass or LessonState.Breaking;
    }

    /// <summary>开关切换后立即关闭感知层自动写入句柄，session 非空时不误伤已有录像。</summary>
    public void OnPolicyChanged(Session? session, Action? closeWriters)
    {
        if (ShouldWriteMedia(session))
        {
            return;
        }

        try
        {
            closeWriters?.Invoke();
        }
        catch
        {
            // 忽略。
        }
    }
}
