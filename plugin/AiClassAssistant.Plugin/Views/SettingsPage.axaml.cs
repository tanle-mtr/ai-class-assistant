using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AiClassAssistant.Plugin.Configuration;
using AiClassAssistant.Plugin.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
        // TunnelService 未注册到 DI（由 AssistantService 内部 new），必须从它的属性取。
        var assistant = IAppHost.TryGetService<AssistantService>();
        Settings = new SettingsViewModel(
            IAppHost.TryGetService<PluginSettings>(),
            Ui.Get(assistant, "Tunnel"));
        InitializeComponent();
        DataContext = this;
        Unloaded += (_, _) => IAppHost.TryGetService<AssistantService>()?.RefreshSettings();
        _ = LoadModelsAsync();
    }

    private async Task LoadModelsAsync()
    {
        try
        {
            var assistant = IAppHost.TryGetService<AssistantService>();
            if (assistant is null) return;
            var models = await assistant.ListModelsAsync().ConfigureAwait(true);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var model in models)
                {
                    if (!string.IsNullOrWhiteSpace(model.Name) && !Settings.CommonModels.Contains(model.Name))
                        Settings.CommonModels.Add(model.Name);
                }
            });
        }
        catch
        {
            // Ollama 未启动时保留预置模型列表
        }
    }

    private void OnOpenSummaryClick(object? sender, RoutedEventArgs e) => WindowHelper.Open<SummaryWindow>();

    private void OnOpenCoursewareClick(object? sender, RoutedEventArgs e) => WindowHelper.Open<CoursewareWindow>();

    private async void OnCreateModelClick(object? sender, RoutedEventArgs e)
    {
        var client = Ui.ResolveService("AiClassAssistant.Plugin.Services.OllamaClient");
        var method = client?.GetType().GetMethods()
            .FirstOrDefault(m => m.Name == "CreateModelAsync" && m.GetParameters().Length == 3);
        if (method is null)
        {
            WindowHelper.Hint("Ollama 服务尚未就绪，请稍后重试。", this);
            return;
        }
        const string prompt = "你是 AI 课堂助手，内置课堂总结、导学案、思维导图、分贝统计等技能，请按技能要求输出简洁的中文 Markdown。";
        try
        {
            if (method.Invoke(client, new object[] { Settings.CustomModelName, Settings.Model, prompt }) is Task<bool> task)
            {
                var ok = await task.ConfigureAwait(true);
                WindowHelper.Hint(ok ? $"专属模型「{Settings.CustomModelName}」已创建。" : "创建失败，请检查 Ollama 服务与模型名。", this);
            }
        }
        catch (Exception ex)
        {
            WindowHelper.Hint($"创建失败：{ex.Message}", this);
        }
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

            // TextbookService 由 AssistantService 内部持有，未注册到 DI。
            var textbook = Ui.Get(IAppHost.TryGetService<AssistantService>(), "Textbook");
            if (textbook is null)
            {
                WindowHelper.Hint("教科书服务尚未就绪，文件已选择但未导入。", this);
                return;
            }
            var text = Ui.Invoke(textbook, "ExtractPdf", path)?.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(text))
            {
                WindowHelper.Hint("未能从 PDF 提取文本，请确认文件不是扫描版。", this);
                return;
            }
            var title = Path.GetFileNameWithoutExtension(path);
            Ui.Invoke(textbook, "Index", $"{Settings.Grade}-{Settings.Region}-{title}", title, text);
            WindowHelper.Hint($"已导入教材：{title}", this);
        }
        catch (Exception ex)
        {
            WindowHelper.Hint($"导入失败：{ex.Message}", this);
        }
    }

    private void OnStartTunnelClick(object? sender, RoutedEventArgs e)
    {
        var tunnel = Ui.Get(IAppHost.TryGetService<AssistantService>(), "Tunnel")
                     ?? Ui.ResolveService("AiClassAssistant.Plugin.Services.TunnelService");
        if (tunnel is null)
        {
            WindowHelper.Hint("隧道服务尚未就绪，请稍后重试。", this);
            return;
        }
        Ui.Invoke(tunnel, "SetToken", Settings.TunnelToken, Settings.TunnelEnabled);
        var started = Settings.TunnelEnabled && Ui.Invoke(tunnel, "Start") is bool ok && ok;
        WindowHelper.Hint(started ? "隧道已启动。" : "隧道未启动：请检查开关、token 与规则。", this);
    }
}
