using System;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace AiClassAssistant.Plugin.Views;

/// <summary>课堂总结独立窗口：三栏总结 + 自绘分贝面积图。</summary>
public partial class SummaryWindow : Window
{
    private readonly SummaryViewModel _viewModel = new();

    public SummaryWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Opened += OnOpened;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        _viewModel.Load();
        RefreshChart();
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>用 Path 自绘分贝面积图：面积渐变、平均值虚线与峰值橙点。</summary>
    private void RefreshChart()
    {
        const double width = 600;
        const double height = 160;
        var points = _viewModel.DbPoints;
        if (points.Count == 0)
        {
            AreaPath.Data = null;
            LinePath.Data = null;
            AveragePath.Data = null;
            PeakDot.IsVisible = false;
            return;
        }

        var max = Math.Max(80, points.Max() * 1.05);
        var builder = new StringBuilder();
        var peakValue = double.MinValue;
        var peakX = 0d;
        var peakY = 0d;

        for (var i = 0; i < points.Count; i++)
        {
            var x = points.Count == 1 ? width / 2 : i * width / (points.Count - 1);
            var y = height - Math.Clamp(points[i] / max, 0, 1) * height;
            builder.Append(i == 0 ? "M " : " L ")
                .Append(x.ToString("0.0", CultureInfo.InvariantCulture)).Append(',')
                .Append(y.ToString("0.0", CultureInfo.InvariantCulture));
            if (points[i] <= peakValue) continue;
            peakValue = points[i];
            peakX = x;
            peakY = y;
        }

        var line = builder.ToString();
        LinePath.Data = Geometry.Parse(line);
        AreaPath.Data = Geometry.Parse(line + $" L {width},{height} L 0,{height} Z");

        var averageY = height - Math.Clamp(_viewModel.AverageDb / max, 0, 1) * height;
        AveragePath.Data = Geometry.Parse(
            $"M 0,{averageY.ToString("0.0", CultureInfo.InvariantCulture)} L {width},{averageY.ToString("0.0", CultureInfo.InvariantCulture)}");

        Canvas.SetLeft(PeakDot, peakX - 4.5);
        Canvas.SetTop(PeakDot, peakY - 4.5);
        PeakDot.IsVisible = true;
    }
}
