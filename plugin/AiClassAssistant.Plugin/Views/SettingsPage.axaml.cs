using System;
using System.Threading.Tasks;
using AiClassAssistant.Plugin.Configuration;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Platform.Storage;
using ClassIsland.Core.Abstractions.Controls;
using ClassIsland.Core.Attributes;
using ClassIsland.Shared;

namespace AiClassAssistant.Plugin.Views;

/// <summary>ClassIsland 设置页：分组配置 + 总结/课件窗口入口。</summary>
[SettingsPageInfo("aiclassassistant.settings", "AI 课堂助手", "\uEA01", "\uEA01")]
public partial class SettingsPage : SettingsPageBase
{
    public SettingsViewModel Settings { get; }

    public SettingsPage()
    {
        Settings = new SettingsViewModel(IAppHost.TryGetService<PluginSettings>());
        InitializeComponent();
        DataContext = this;
    }

    private void OnOpenSummaryClick(object? sender, RoutedEventArgs e) => WindowHelper.Open<SummaryWindow>();

    private void OnOpenCoursewareClick(object? sender, RoutedEventArgs e) => WindowHelper.Open<CoursewareWindow>();

    private void OnCreateModelClick(object? sender, RoutedEventArgs e)
    {
        var client = Ui.ResolveService("AiClassAssistant.Plugin.Services.OllamaClient");
        if (client is null)
        {
            WindowHelper.Hint("Ollama 服务尚未就绪，请稍后重试。", this);
            return;
        }
        var result = Ui.Invoke(client, "CreateCustomModel", Settings.CustomModelName);
        WindowHelper.Hint(result?.ToString() ?? $"已提交创建专属模型：{Settings.CustomModelName}", this);
    }

    private async void OnImportPdfClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择教材 PDF",
                AllowMultiple = false,
                FileTypeFilter = new[] { FilePickerFileTypes.Pdf }
            });
            if (files.Count == 0) return;
            var path = files[0].TryGetLocalPath();
            if (path is null) return;

            var textbook = Ui.ResolveService("AiClassAssistant.Plugin.Services.TextbookService");
            if (textbook is null)
            {
                WindowHelper.Hint("教科书服务尚未就绪，文件已选择但未导入。", this);
                return;
            }
            Ui.Invoke(textbook, "ImportPdf", path, Settings.Grade, Settings.Region);
            WindowHelper.Hint($"已导入教材：{files[0].Name}", this);
        }
        catch (Exception ex)
        {
            WindowHelper.Hint($"导入失败：{ex.Message}", this);
        }
    }

    private void OnStartTunnelClick(object? sender, RoutedEventArgs e)
    {
        var tunnel = Ui.ResolveService("AiClassAssistant.Plugin.Services.TunnelService");
        if (tunnel is null)
        {
            WindowHelper.Hint("隧道服务尚未就绪，请稍后重试。", this);
            return;
        }
        var result = Ui.Invoke(tunnel, "StartAsync", Settings.TunnelToken, Settings.TunnelRules)
                     ?? Ui.Invoke(tunnel, "Start", Settings.TunnelToken, Settings.TunnelRules);
        if (result is Task task)
        {
            _ = task.ContinueWith(t => Dispatcher.UIThread.Post(() => WindowHelper.Hint(
                t.IsFaulted ? "隧道启动失败，请检查 token 与规则。" : "隧道已启动。", this)),
                TaskScheduler.Default);
            return;
        }
        WindowHelper.Hint("隧道启动命令已提交。", this);
    }
}
