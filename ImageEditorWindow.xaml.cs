using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace H08Multispectral;

public partial class ImageEditorWindow : Window
{
    private readonly ImageEditorService _imageEditorService = new();
    private readonly string _imagePath;

    private BitmapSource? _originalImage;
    private BitmapSource? _baseImage;
    private BitmapSource? _editedImage;
    private double _zoom = 1.0;
    private bool _isUpdatingSliders;

    public ImageEditorWindow(string imagePath)
    {
        InitializeComponent();
        _imagePath = imagePath;
        FileNameText.Text = Path.GetFileName(imagePath);
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _originalImage = _imageEditorService.LoadImage(_imagePath);
            _baseImage = _originalImage;
            _editedImage = _originalImage;
            UpdatePreview();
            EditorControlsPanel.IsEnabled = true;
            SetStatus("Image loaded.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetStatus($"Load failed: {ex.Message}");
        }
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e)
    {
        SetZoom(_zoom + 0.1);
    }

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
    {
        SetZoom(_zoom - 0.1);
    }

    private void FitButton_Click(object sender, RoutedEventArgs e)
    {
        SetZoom(1.0);
        SetStatus("Fit view.");
    }

    private void ResetViewButton_Click(object sender, RoutedEventArgs e)
    {
        SetZoom(1.0);
        SetStatus("View reset.");
    }

    private void RotateLeftButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyTransform(image => _imageEditorService.RotateLeft(image), "Rotated left.");
    }

    private void RotateRightButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyTransform(image => _imageEditorService.RotateRight(image), "Rotated right.");
    }

    private void FlipHorizontalButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyTransform(image => _imageEditorService.FlipHorizontal(image), "Flipped horizontal.");
    }

    private void FlipVerticalButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyTransform(image => _imageEditorService.FlipVertical(image), "Flipped vertical.");
    }

    private void AdjustmentSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingSliders || _baseImage is null)
        {
            return;
        }

        ApplyCurrentAdjustments();
    }

    private void SharpnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded || _isUpdatingSliders)
        {
            return;
        }

        SetStatus("Sharpness adjustment TODO.");
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editedImage is null)
        {
            SetStatus("No image to save.");
            return;
        }

        try
        {
            _imageEditorService.SaveImage(_editedImage, _imagePath);
            _originalImage = _imageEditorService.LoadImage(_imagePath);
            _baseImage = _originalImage;
            _editedImage = _originalImage;
            ResetAdjustmentSliders();
            UpdatePreview();
            SetStatus("Image saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            SetStatus($"Save failed: {ex.Message}");
        }
    }

    private void SaveAsButton_Click(object sender, RoutedEventArgs e)
    {
        SaveAsWithDialog();
    }

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_editedImage is null)
        {
            SetStatus("No image to export.");
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_imagePath) ?? AppContext.BaseDirectory;
            var name = Path.GetFileNameWithoutExtension(_imagePath);
            var exportPath = Path.Combine(directory, $"{name}_export_{DateTime.Now:HHmmss}.png");
            _imageEditorService.SaveImage(_editedImage, exportPath);
            SetStatus($"Exported: {Path.GetFileName(exportPath)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            SetStatus($"Export failed: {ex.Message}");
        }
    }

    private void CropModeButton_Click(object sender, RoutedEventArgs e)
    {
        SetStatus("Crop mode TODO.");
    }

    private void ResetEditsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_originalImage is null)
        {
            return;
        }

        _baseImage = _originalImage;
        _editedImage = _originalImage;
        ResetAdjustmentSliders();
        SetZoom(1.0);
        UpdatePreview();
        SetStatus("Edits reset.");
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    public void ApplyCrop(Rect cropArea)
    {
        if (_editedImage is null || cropArea.Width < 1 || cropArea.Height < 1)
        {
            return;
        }

        var rect = new Int32Rect(
            (int)Math.Round(cropArea.X),
            (int)Math.Round(cropArea.Y),
            Math.Max(1, (int)Math.Round(cropArea.Width)),
            Math.Max(1, (int)Math.Round(cropArea.Height)));
        ApplyTransform(img => _imageEditorService.CropImage(img, rect), $"Cropped: {rect.Width}×{rect.Height} px");
    }

    private void SaveAsWithDialog()
    {
        if (_editedImage is null)
        {
            SetStatus("No image to save.");
            return;
        }

        try
        {
            var savedPath = _imageEditorService.SaveImageAs(_editedImage, _imagePath);
            SetStatus(savedPath is null ? "Save As cancelled." : $"Saved: {Path.GetFileName(savedPath)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            SetStatus($"Save As failed: {ex.Message}");
        }
    }

    private void ApplyTransform(Func<BitmapSource, BitmapSource> transform, string status)
    {
        if (_editedImage is null)
        {
            SetStatus("No image loaded.");
            return;
        }

        try
        {
            // Transform duoc ap dung len anh dang preview, sau do reset slider de base moi ro rang.
            _baseImage = transform(_editedImage);
            _editedImage = _baseImage;
            ResetAdjustmentSliders();
            UpdatePreview();
            SetStatus(status);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            SetStatus($"Transform failed: {ex.Message}");
        }
    }

    private void ApplyCurrentAdjustments()
    {
        if (_baseImage is null)
        {
            return;
        }

        _editedImage = _imageEditorService.AdjustImage(
            _baseImage,
            BrightnessSlider.Value,
            ContrastSlider.Value,
            SaturationSlider.Value);
        UpdatePreview();
        SetStatus("Adjustments updated.");
    }

    private void ResetAdjustmentSliders()
    {
        _isUpdatingSliders = true;
        BrightnessSlider.Value = 0;
        ContrastSlider.Value = 0;
        SaturationSlider.Value = 0;
        SharpnessSlider.Value = 0;
        _isUpdatingSliders = false;
    }

    private void SetZoom(double value)
    {
        _zoom = Math.Clamp(value, 0.2, 4.0);
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        PreviewImage.Source = _editedImage;
        ImageScaleTransform.ScaleX = _zoom;
        ImageScaleTransform.ScaleY = _zoom;
        ZoomText.Text = $"Zoom: {(int)Math.Round(_zoom * 100)}%";
    }

    private void SetStatus(string message)
    {
        var userMessage = GetUserFacingStatus(message);
        EditorStatusText.Text = userMessage;
        var lower = message.ToLowerInvariant();
        var brush = lower.Contains("failed") || lower.Contains("no image")
            ? (Brush)FindResource("ErrorBrush")
            : lower.Contains("todo") || lower.Contains("cancelled")
                ? (Brush)FindResource("WarningBrush")
                : (Brush)FindResource("ActiveLightBrush");

        EditorStatusText.Foreground = brush;
        EditorStatusDot.Fill = brush;
    }

    private static string GetUserFacingStatus(string detailedMessage)
    {
        System.Diagnostics.Debug.WriteLine(detailedMessage);

        if (detailedMessage.StartsWith("Load failed:", StringComparison.OrdinalIgnoreCase))
        {
            return "Unable to load the image. Check its format and file permissions.";
        }

        if (detailedMessage.StartsWith("Save failed:", StringComparison.OrdinalIgnoreCase) ||
            detailedMessage.StartsWith("Save As failed:", StringComparison.OrdinalIgnoreCase))
        {
            return "Unable to save the image. Check the destination and write permission.";
        }

        if (detailedMessage.StartsWith("Export failed:", StringComparison.OrdinalIgnoreCase))
        {
            return "Unable to export the image. Check the destination and write permission.";
        }

        if (detailedMessage.StartsWith("Transform failed:", StringComparison.OrdinalIgnoreCase))
        {
            return "Unable to transform this image format.";
        }

        return detailedMessage;
    }
}
