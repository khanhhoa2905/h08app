namespace H08Multispectral;

public sealed class CaptureProfile
{
    public string Name { get; set; } = string.Empty;

    public string LightId { get; set; } = string.Empty;

    public int ZoomPercent { get; set; }

    public string ExposureMode { get; set; } = "Full Auto";

    public string WhiteBalanceMode { get; set; } = "Auto";

    public bool IsTemplate { get; set; }

    public override string ToString() => IsTemplate ? UiText.Text(Name) : Name;
}
