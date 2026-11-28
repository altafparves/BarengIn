using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace BarengIn.Desktop.Views;

public partial class KtmViewerWindow : Window
{
    private readonly string? imagePath;
    private Bitmap? bitmap;
    private double zoom = 1.0;
    private int rotation;
    private bool fit = true;

    public KtmViewerWindow()
        : this("KTM document", null)
    {
    }

    public KtmViewerWindow(string title, string? path)
    {
        InitializeComponent();
        imagePath = path;
        lblViewerTitle.Text = title;
        lblViewerFile.Text = path ?? "No file on this computer";

        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            try
            {
                bitmap = new Bitmap(path);
                imgFull.Source = bitmap;
            }
            catch
            {
                bitmap = null;
            }
        }

        bool hasImage = bitmap is not null;
        lblNoImage.IsVisible = !hasImage;
        svImage.IsVisible = hasImage;
        btnOpenExternal.IsEnabled = hasImage;
        ApplyView();
    }

    protected override void OnClosed(EventArgs e)
    {
        imgFull.Source = null;
        bitmap?.Dispose();
        bitmap = null;
        base.OnClosed(e);
    }

    private void ApplyView()
    {
        ltImage.LayoutTransform = new RotateTransform(rotation);
        if (fit || bitmap is null)
        {
            svImage.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            svImage.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            imgFull.Width = double.NaN;
            imgFull.Height = double.NaN;
            btnZoomFit.Content = "Fit";
            return;
        }

        svImage.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        svImage.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        imgFull.Width = bitmap.Size.Width * zoom;
        imgFull.Height = bitmap.Size.Height * zoom;
        btnZoomFit.Content = $"{zoom * 100:0}%";
    }

    private void btnZoomIn_Click(object? sender, RoutedEventArgs e)
    {
        zoom = fit ? 1.0 : Math.Min(4.0, zoom * 1.25);
        fit = false;
        ApplyView();
    }

    private void btnZoomOut_Click(object? sender, RoutedEventArgs e)
    {
        zoom = fit ? 0.8 : Math.Max(0.2, zoom / 1.25);
        fit = false;
        ApplyView();
    }

    private void btnZoomFit_Click(object? sender, RoutedEventArgs e)
    {
        fit = true;
        zoom = 1.0;
        ApplyView();
    }

    private void btnRotate_Click(object? sender, RoutedEventArgs e)
    {
        rotation = (rotation + 90) % 360;
        ApplyView();
    }

    private void btnOpenExternal_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(imagePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(imagePath) { UseShellExecute = true });
        }
        catch
        {
            // No default image viewer available; the in-app preview still works.
        }
    }

    private void btnClose_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
