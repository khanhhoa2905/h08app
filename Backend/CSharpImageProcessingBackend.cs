using System.Windows.Media.Imaging;

namespace H08Multispectral.Backend;

public sealed class CSharpImageProcessingBackend : IImageProcessingBackend
{
    private readonly ImageEditorService _imageEditorService = new();

    public string Name => "C# WPF Imaging";

    public BitmapSource Adjust(BitmapSource source, double brightness, double contrast, double saturation)
    {
        return _imageEditorService.AdjustImage(source, brightness, contrast, saturation);
    }
}
