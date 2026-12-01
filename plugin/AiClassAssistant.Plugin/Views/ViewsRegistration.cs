using ClassIsland.Core.Extensions.Registry;
using Microsoft.Extensions.DependencyInjection;

namespace AiClassAssistant.Plugin.Views;

/// <summary>视图注册：主界面组件与设置页（独立窗口按需创建，无需注册为服务）。</summary>
public static class ViewsRegistration
{
    public static void RegisterViews(this Plugin plugin, IServiceCollection services)
    {
        services.AddComponent<AssistantComponent>();
        services.AddSettingsPageGroup("aiclassassistant", "\uEA01", "AI 课堂助手")
            .AddSettingsPage<SettingsPage>();
    }
}
