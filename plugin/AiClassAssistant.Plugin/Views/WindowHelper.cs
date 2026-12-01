using Avalonia;
using Avalonia.Controls;
using ClassIsland.Core.Controls;

namespace AiClassAssistant.Plugin.Views;

/// <summary>独立窗口的统一打开入口。</summary>
internal static class WindowHelper
{
    public static T Open<T>() where T : Window, new()
    {
        var window = new T();
        window.Show();
        return window;
    }

    public static void Hint(string message, Visual? owner = null)
    {
        try
        {
            CommonTaskDialogs.ShowDialog("AI 课堂助手", message, owner!);
        }
        catch
        {
            // ClassIsland 对话框宿主不可用时静默降级
        }
    }
}
