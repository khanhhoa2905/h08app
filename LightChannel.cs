namespace H08Multispectral;

public class LightChannel
{
    private string _displayName = string.Empty;
    public LightChannel(
        string id,
        string displayName,
        string shortName,
        string groupName,
        string colorHex,
        string icon,
        string shapeType)
    {
        Id = id;
        DisplayName = displayName;
        ShortName = shortName;
        GroupName = groupName;
        ColorHex = colorHex;
        Icon = icon;
        ShapeType = shapeType;
    }

    public string Id { get; set; }

    public string DisplayName { get => UiText.Text(_displayName); set => _displayName = value; }

    public string ShortName { get; set; }

    public string GroupName { get; set; }

    public string ColorHex { get; set; }

    public string Icon { get; set; }

    public string ShapeType { get; set; }

    public bool IsOn { get; set; }

    public bool IsSelected { get; set; }
}
