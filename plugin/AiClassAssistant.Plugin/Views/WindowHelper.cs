using Avalonia;
using Avalonia.Controls;
using ClassIsland.Core.Controls;

namespace AiClassAssistant.Plugin.Views;

/// <summary>独立窗口的统一打开入口。</summary>
internal static class WindowHelper
{
    // 窗口必须保持强引用，且同类窗口只开一个：
    // 否则反复点按钮会叠出一堆窗口，且局部变量被 GC 后窗口行为不可预测。
    private static readonly Dictionary<Type, Window> Opened = new();

    public static T Open<T>() where T : Window, new()
    {
        Type key = typeof(T);
        if (Opened.TryGetValue(key, out Window? existing) && existing.IsVisible)
        {
            existing.Activate();
            return (T)existing;
        }

        var window = new T();
        Opened[key] = window;
        window.Closed += (_, _) => Opened.Remove(key);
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
