using System.IO;
using System.Text.Json;

namespace H08Multispectral;

public sealed class CaptureMetadata
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string FileName { get; set; } = string.Empty;
    public string CapturedAt { get; set; } = string.Empty;
    public string SampleId { get; set; } = string.Empty;
    public string Operator { get; set; } = string.Empty;
    public string LightId { get; set; } = string.Empty;
    public string LightName { get; set; } = string.Empty;
    public int ZoomPercent { get; set; }
    public bool IcrEnabled { get; set; }
    public bool MotorOn { get; set; }
    public string Resolution { get; set; } = string.Empty;
    public string ProfileName { get; set; } = string.Empty;

    public static string GetSidecarPath(string imagePath) => imagePath + ".meta.json";

    public static void SaveForImage(string imagePath, CaptureMetadata metadata)
    {
        try
        {
            var json = JsonSerializer.Serialize(metadata, JsonOptions);
            File.WriteAllText(GetSidecarPath(imagePath), json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Non-fatal: image itself is already saved.
        }
    }

    public static CaptureMetadata? TryLoadForImage(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        var sidecar = GetSidecarPath(imagePath);
        if (!File.Exists(sidecar)) return null;
        try
        {
            var json = File.ReadAllText(sidecar);
            return JsonSerializer.Deserialize<CaptureMetadata>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public string ToSummaryLine(bool english)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(LightName)) parts.Add(LightName);
        else if (!string.IsNullOrWhiteSpace(LightId)) parts.Add(LightId);
        parts.Add($"Zoom {ZoomPercent}%");
        parts.Add(IcrEnabled ? "ICR: ON" : "ICR: OFF");
        if (MotorOn) parts.Add("Motor: ON");
        if (!string.IsNullOrWhiteSpace(Resolution)) parts.Add(Resolution);
        if (!string.IsNullOrWhiteSpace(SampleId)) parts.Add((english ? "Sample: " : "Mẫu: ") + SampleId);
        if (!string.IsNullOrWhiteSpace(Operator)) parts.Add((english ? "By: " : "Bởi: ") + Operator);
        return string.Join("  •  ", parts);
    }
}
