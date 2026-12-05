using System.Windows.Media.Imaging;

namespace H08Multispectral.Backend;

public sealed class PythonImageProcessingBackend : IImageProcessingBackend
{
    public string Name => "Python/OpenCV TODO";

    public BitmapSource Adjust(BitmapSource source, double brightness, double contrast, double saturation)
    {
        // Future: call Python/OpenCV backend for advanced image processing.
        // Current app does not require Python and should build/run without external dependencies.
        return source;
    }
}
