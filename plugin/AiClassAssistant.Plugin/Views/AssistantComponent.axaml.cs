using System;
using AiClassAssistant.Plugin.Configuration;
using AiClassAssistant.Plugin.Services;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Shared;

namespace AiClassAssistant.Plugin.Views;

/// <summary>ClassIsland 主界面组件：当前课程、录制状态与快捷操作。</summary>
[ComponentInfo("A1C1A55A-1E77-4E9F-9C3E-8B9F1A2D3E01", "AI 课堂助手", "\uEA01", "课程状态、课堂分贝与一键总结")]
public partial class AssistantComponent : ComponentBase
{
    private readonly AssistantViewModel _viewModel = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public AssistantComponent()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _timer.Tick += (_, _) => _viewModel.Refresh();
    }

    private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _viewModel.Attach(IAppHost.TryGetService<AssistantService>(), IAppHost.TryGetService<PluginSettings>());
        _timer.Start();
    }

    private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        _viewModel.Detach();
    }

    private async void OnSummaryClick(object? sender, RoutedEventArgs e)
    {
        var assistant = IAppHost.TryGetService<AssistantService>();
        if (assistant is not null && assistant.CurrentSession is not null)
        {
            try
            {
                await assistant.GenerateSummaryNow().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                WindowHelper.Hint($"AI 总结生成失败，将显示模板总结：{ex.Message}", this);
            }
        }
        WindowHelper.Open<SummaryWindow>();
    }

    private void OnExportClick(object? sender, RoutedEventArgs e)
    {
        var assistant = IAppHost.TryGetService<AssistantService>();
        var exporter = assistant?.Exporter ?? IAppHost.TryGetService<Exporter>();
        if (exporter is null)
        {
            WindowHelper.Hint("导出服务尚未就绪，请稍后重试。", this);
            return;
        }
        try
        {
            var count = assistant is not null
                ? assistant.ExportNow().Count
                : (Ui.Invoke(exporter, "ExportUnclassified") as System.Collections.ICollection)?.Count ?? 0;
            WindowHelper.Hint(count > 0 ? $"已导出 {count} 份课堂资料。" : "暂无可导出的课堂资料。", this);
        }
        catch (Exception ex)
        {
            WindowHelper.Hint($"导出失败：{ex.Message}", this);
        }
    }

    private void OnSettingsClick(object? sender, RoutedEventArgs e) => WindowHelper.Hint("请在 ClassIsland 设置 → AI 课堂助手 中配置插件。");
}
