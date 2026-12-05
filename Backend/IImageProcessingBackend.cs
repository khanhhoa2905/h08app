using System.Windows.Media.Imaging;

namespace H08Multispectral.Backend;

public interface IImageProcessingBackend
{
    string Name { get; }

    BitmapSource Adjust(BitmapSource source, double brightness, double contrast, double saturation);
}
