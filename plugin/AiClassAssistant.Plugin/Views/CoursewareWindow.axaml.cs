using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AiClassAssistant.Plugin.Views;

/// <summary>课件上传独立窗口：拖拽/选择文件、科目胶囊、上传进度。</summary>
public partial class CoursewareWindow : Window
{
    private readonly CoursewareViewModel _viewModel =
        new(Ui.ResolveService("AiClassAssistant.Plugin.Configuration.PluginSettings"));

    public CoursewareWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Opened += (_, _) => Dispatcher.UIThread.Post(RefreshSubjectStyles);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DragDropEffects.Copy;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var files = e.DataTransfer.TryGetFiles()?.ToArray();
        if (files is null || files.Length == 0) return;
        _viewModel.AddFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>());
        e.Handled = true;
    }

    private async void OnPickFilesClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择课件",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("课件与文档")
                    {
                        Patterns = new[] { "*.pdf", "*.ppt", "*.pptx", "*.doc", "*.docx", "*.png", "*.jpg" }
                    },
                    FilePickerFileTypes.All
                }
            });
            _viewModel.AddFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>());
        }
        catch (Exception ex)
        {
            WindowHelper.Hint($"选择文件失败：{ex.Message}", this);
        }
    }

    private void OnSubjectClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not SubjectItem item) return;
        _viewModel.SelectedSubject = item;
        RefreshSubjectStyles();
    }

    private void RefreshSubjectStyles()
    {
        var primary = new SolidColorBrush(Color.Parse("#0F766E"));
        var text2 = new SolidColorBrush(Color.Parse("#334155"));
        var border = new SolidColorBrush(Color.Parse("#E2E8F0"));
        foreach (var button in SubjectsControl.GetVisualDescendants().OfType<Button>())
        {
            if (button.DataContext is not SubjectItem item) continue;
            var selected = ReferenceEquals(item, _viewModel.SelectedSubject);
            button.Background = selected ? primary : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : text2;
            button.BorderBrush = selected ? primary : border;
        }
    }

    private void OnAddSubjectClick(object? sender, RoutedEventArgs e)
    {
        _viewModel.AddSubject();
        Dispatcher.UIThread.Post(RefreshSubjectStyles);
    }

    private async void OnUploadClick(object? sender, RoutedEventArgs e) => await _viewModel.UploadAsync();
}
