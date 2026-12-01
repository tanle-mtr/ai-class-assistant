using System.IO;
using AiClassAssistant.Plugin.Configuration;
using AiClassAssistant.Plugin.Services;
using AiClassAssistant.Plugin.Views;
using ClassIsland.Core;
using ClassIsland.Core.Abstractions;
using ClassIsland.Core.Attributes;
using ClassIsland.Core.Extensions.Registry;
using ClassIsland.Shared;
using ClassIsland.Shared.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AiClassAssistant.Plugin;

/// <summary>AI 课堂助手插件入口。</summary>
[PluginEntrance]
public class Plugin : PluginBase
{
    public PluginSettings Settings { get; set; } = new();

    public override void Initialize(HostBuilderContext context, IServiceCollection services)
    {
        var settingsPath = Path.Combine(PluginConfigFolder, "Settings.json");
        Settings = ConfigureFileHelper.LoadConfig<PluginSettings>(settingsPath);
        Settings.PropertyChanged += (_, _) =>
            ConfigureFileHelper.SaveConfig(settingsPath, Settings);

        // 升级用户可在设置页指定旧版 data/ 目录；插件部署在 ClassIsland 目录下，
        // 自动探测通常找不到项目工作区的旧数据。必须在任何服务构造 LegacyData.Root 之前设置。
        if (!string.IsNullOrWhiteSpace(Settings.LegacyDataRoot))
        {
            LegacyData.SetRoot(Settings.LegacyDataRoot);
        }

        services.AddSingleton(Settings);
        services.AddSingleton<AssistantService>();
        services.AddSingleton<SessionManager>();
        services.AddSingleton<SummaryPipeline>();
        services.AddSingleton<Exporter>();
        services.AddSingleton<OllamaClient>();
        services.AddSingleton<SkillLibrary>();

        // 组件与设置页在 Views/ 由 UI 层注册（见 RegisterViews 扩展）
        this.RegisterViews(services);

        AppBase.Current.AppStarted += (_, _) =>
        {
            try
            {
                IAppHost.GetService<AssistantService>()?.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[AI课堂助手] 启动失败: {ex.Message}");
            }
        };
        AppBase.Current.AppStopping += (_, _) =>
        {
            try
            {
                IAppHost.GetService<AssistantService>()?.Shutdown();
            }
            catch
            {
                // 忽略停机异常
            }
        };
    }
}
