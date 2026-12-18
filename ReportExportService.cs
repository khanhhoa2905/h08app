using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace H08Multispectral;

public static class ReportExportService
{
    public static string ExportSampleReport(IReadOnlyList<string> imagePaths, string? sampleTitle, string operatorName, bool english)
    {
        var validPaths = imagePaths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).Take(24).ToList();
        if (validPaths.Count == 0)
        {
            throw new InvalidOperationException(english ? "No images available to export report." : "Chưa có ảnh nào để xuất báo cáo.");
        }

        var targetDir = Path.GetDirectoryName(validPaths[0]) ?? AppContext.BaseDirectory;
        var firstMeta = CaptureMetadata.TryLoadForImage(validPaths[0]);
        var resolvedSample = !string.IsNullOrWhiteSpace(sampleTitle)
            ? sampleTitle.Trim()
            : !string.IsNullOrWhiteSpace(firstMeta?.SampleId)
                ? firstMeta.SampleId
                : (english ? "General_Session" : "Phien_Chup");

        var safeSample = new string(resolvedSample.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
        var reportFileName = $"Report_{safeSample}_{DateTime.Now:yyyyMMdd_HHmmss}.html";
        var reportPath = Path.Combine(targetDir, reportFileName);

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine($"<html lang=\"{(english ? "en" : "vi")}\"><head><meta charset=\"utf-8\" />");
        sb.AppendLine($"<title>{WebUtility.HtmlEncode(english ? "Multispectral Inspection Report" : "Phiếu Báo Cáo Chụp Đa Phổ")} - {WebUtility.HtmlEncode(resolvedSample)}</title>");
        sb.AppendLine("""
<style>
  :root { color-scheme: light; }
  * { box-sizing: border-box; }
  body { font-family: 'Segoe UI', system-ui, -apple-system, sans-serif; margin: 0; padding: 28px; background: #F1F5F9; color: #0F172A; }
  .sheet { max-width: 1060px; margin: 0 auto; background: #FFFFFF; border: 1px solid #CBD5E1; border-radius: 14px; padding: 32px; box-shadow: 0 8px 24px rgba(15,23,42,0.06); }
  .topbar { display: flex; justify-content: space-between; align-items: flex-start; border-bottom: 2px solid #0284C7; padding-bottom: 16px; margin-bottom: 20px; }
  .brand { display: flex; align-items: center; gap: 12px; }
  .badge { background: linear-gradient(135deg, #0284C7, #2563EB); color: #FFF; font-weight: 700; padding: 10px 12px; border-radius: 10px; font-size: 15px; }
  h1 { margin: 0; font-size: 21px; color: #0F172A; }
  .sub { margin: 3px 0 0; font-size: 12.5px; color: #475569; }
  .print-btn { background: #0284C7; color: #FFF; border: none; border-radius: 8px; padding: 10px 16px; font-weight: 600; font-size: 13px; cursor: pointer; }
  .print-btn:hover { background: #0369A1; }
  .meta-grid { display: grid; grid-template-columns: repeat(4, 1fr); gap: 12px; background: #F8FAFC; border: 1px solid #E2E8F0; border-radius: 10px; padding: 14px 16px; margin-bottom: 22px; }
  .meta-item span { display: block; font-size: 11px; color: #64748B; text-transform: uppercase; letter-spacing: 0.04em; }
  .meta-item strong { font-size: 13.5px; color: #0F172A; }
  .gallery { display: grid; grid-template-columns: repeat(2, 1fr); gap: 18px; }
  .card { border: 1px solid #E2E8F0; border-radius: 10px; overflow: hidden; background: #FFF; break-inside: avoid; }
  .img-wrap { background: #0F172A; aspect-ratio: 16 / 10; display: flex; align-items: center; justify-content: center; overflow: hidden; }
  .img-wrap img { max-width: 100%; max-height: 100%; object-fit: contain; }
  .card-body { padding: 12px 14px; }
  .card-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; margin-bottom: 6px; }
  .fname { font-weight: 600; font-size: 13px; color: #0F172A; word-break: break-all; }
  .wl-pill { background: #E0F2FE; color: #0369A1; border: 1px solid #BAE6FD; border-radius: 6px; padding: 2px 8px; font-size: 11px; font-weight: 700; white-space: nowrap; }
  .specs { font-size: 12px; color: #475569; line-height: 1.5; }
  .notes { margin-top: 24px; border-top: 1px solid #E2E8F0; padding-top: 14px; font-size: 12px; color: #64748B; display: flex; justify-content: space-between; }
  @media print {
    body { background: #FFF; padding: 0; }
    .sheet { box-shadow: none; border: none; padding: 12px; max-width: none; }
    .no-print { display: none !important; }
  }
</style>
</head><body><div class="sheet">
""");

        var heading = english ? "Multispectral Imaging Inspection Report" : "Phiếu Báo Cáo Kết Quả Chụp Đa Phổ";
        var printLabel = english ? "🖨 Print / Save as PDF" : "🖨 In / Lưu PDF";
        sb.AppendLine($"<div class=\"topbar\"><div class=\"brand\"><div class=\"badge\">H08</div><div><h1>{heading}</h1><p class=\"sub\">Sony FCB-ER8530 Multispectral Station</p></div></div>");
        sb.AppendLine($"<button class=\"print-btn no-print\" onclick=\"window.print()\">{printLabel}</button></div>");

        sb.AppendLine("<div class=\"meta-grid\">");
        sb.AppendLine($"<div class=\"meta-item\"><span>{(english ? "Sample ID" : "Mã mẫu")}</span><strong>{WebUtility.HtmlEncode(resolvedSample)}</strong></div>");
        sb.AppendLine($"<div class=\"meta-item\"><span>{(english ? "Exported At" : "Thời gian xuất")}</span><strong>{DateTime.Now:yyyy-MM-dd HH:mm:ss}</strong></div>");
        sb.AppendLine($"<div class=\"meta-item\"><span>{(english ? "Operator" : "Người thực hiện")}</span><strong>{WebUtility.HtmlEncode(operatorName)}</strong></div>");
        sb.AppendLine($"<div class=\"meta-item\"><span>{(english ? "Image Count" : "Số lượng ảnh")}</span><strong>{validPaths.Count}</strong></div>");
        sb.AppendLine("</div><div class=\"gallery\">");

        foreach (var path in validPaths)
        {
            var info = new FileInfo(path);
            var meta = CaptureMetadata.TryLoadForImage(path);
            var bytes = File.ReadAllBytes(path);
            var ext = info.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || info.Extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ? "jpeg" : "png";
            var dataUri = $"data:image/{ext};base64,{Convert.ToBase64String(bytes)}";
            var lightBadge = !string.IsNullOrWhiteSpace(meta?.LightId) ? meta.LightId : RecentImageItem.FromPath(path).LightId;
            var specText = meta is not null
                ? meta.ToSummaryLine(english)
                : $"{(english ? "Captured: " : "Chụp lúc: ")}{info.LastWriteTime:yyyy-MM-dd HH:mm:ss}";

            sb.AppendLine("<div class=\"card\">");
            sb.AppendLine($"<div class=\"img-wrap\"><img src=\"{dataUri}\" alt=\"{WebUtility.HtmlEncode(info.Name)}\" /></div>");
            sb.AppendLine("<div class=\"card-body\">");
            sb.AppendLine($"<div class=\"card-head\"><span class=\"fname\">{WebUtility.HtmlEncode(info.Name)}</span><span class=\"wl-pill\">{WebUtility.HtmlEncode(lightBadge)}</span></div>");
            sb.AppendLine($"<div class=\"specs\">{WebUtility.HtmlEncode(specText)}</div>");
            sb.AppendLine("</div></div>");
        }

        sb.AppendLine("</div>");
        sb.AppendLine($"<div class=\"notes\"><span>H08 Multispectral Imaging Control</span><span>{WebUtility.HtmlEncode(reportFileName)}</span></div>");
        sb.AppendLine("</div></body></html>");

        File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);
        return reportPath;
    }

    public static void OpenReportInBrowser(string reportPath)
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = reportPath,
            UseShellExecute = true
        });
    }
}
