using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace H08Multispectral;

/// <summary>UI translations only. Device commands, paths and user-entered names stay unchanged.</summary>
public static class UiText
{
    public static string Language { get; set; } = "vi";
    private static readonly Dictionary<string, string> EnToVi = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ViToEn = new(StringComparer.Ordinal);

    static UiText()
    {
        Register(new Dictionary<string, string>
        {
            ["Operate"] = "Vận hành", ["Adjust"] = "Điều chỉnh", ["Photos"] = "Ảnh chụp", ["Edit image"] = "Chỉnh ảnh", ["OCR Analysis"] = "Phân tích OCR", ["OCR Image A"] = "Phân tích OCR ảnh A", ["IPI Analysis"] = "Phân tích IPI", ["IPI Image A"] = "Phân tích IPI ảnh A",
            ["OCR Analysis"] = "Phân tích OCR", ["OCR image A"] = "Phân tích OCR ảnh A", ["Passed"] = "Đạt", ["Failed"] = "Không đạt",
            ["Capture"] = "Chụp ảnh", ["Autofocus"] = "Tự lấy nét", ["Hold image"] = "Giữ hình", ["Resume video"] = "Tiếp tục hình",
            ["Review"] = "Xem lại", ["Profile"] = "Cấu hình", ["Set up"] = "Thiết lập", ["Apply"] = "Áp dụng",
            ["All lights off"] = "Tắt tất cả đèn", ["Selected:"] = "Đã chọn:", ["Light on:"] = "Đang bật:",
            ["Not selected"] = "Chưa chọn", ["Not on"] = "Chưa bật", ["Unconfirmed"] = "Chưa xác nhận",
            ["Turn light off"] = "Tắt đèn", ["Turn selected light on"] = "Bật đèn đã chọn",
            ["On requested"] = "Đã yêu cầu bật", ["Off requested"] = "Đã yêu cầu tắt", ["Turn filter motor on"] = "Bật motor kính lọc", ["Turn filter motor off"] = "Tắt motor kính lọc",
            ["Ready"] = "Sẵn sàng", ["Preparing controls"] = "Đang chuẩn bị điều khiển", ["Waiting for video"] = "Đang chờ hình ảnh",
            ["Light controller not ready"] = "Bộ đèn chưa sẵn sàng", ["Waiting for lights-off confirmation"] = "Đang chờ xác nhận tắt đèn",
            ["No light is on"] = "Chưa bật đèn", ["Light state is unconfirmed"] = "Chưa xác nhận trạng thái đèn",
            ["Image saved\nTap to review"] = "Đã lưu ảnh\nChạm để xem", ["Latest image"] = "Ảnh mới nhất",
            ["Captured images"] = "Ảnh đã chụp", ["Compare two images"] = "So sánh hai ảnh", ["Image A"] = "Ảnh A", ["Image B"] = "Ảnh B",
            ["Select image A"] = "Chọn ảnh A", ["Select image B"] = "Chọn ảnh B", ["Zoom out"] = "Thu nhỏ", ["Zoom in"] = "Phóng to",
            ["Fit"] = "Vừa khung", ["Edit image A"] = "Chỉnh ảnh A", ["Drag to pan while zoomed in"] = "Kéo ảnh để di chuyển khi phóng to",
            ["No image"] = "Chưa có ảnh", ["At least two images are needed to compare"] = "Cần ít nhất hai ảnh để so sánh",
            ["Place two images side by side"] = "Đặt hai ảnh cạnh nhau để đối chiếu",
            ["Place two images side by side. Each display can review its own images."] = "Đặt hai ảnh cạnh nhau để đối chiếu. Mỗi màn có thể chọn ảnh riêng.",
            ["Capture an image on the Operate page to review it here."] = "Chụp ảnh ở trang Vận hành để xem lại tại đây.",
            ["Cannot open the image. Check that the file is still in the capture folder."] = "Không mở được ảnh. Kiểm tra tệp ảnh còn trong thư mục lưu.",
            ["Saved image. Tap to review, zoom or compare."] = "Ảnh vừa lưu. Chạm để xem, phóng to hoặc so sánh.",
            ["Capture and save the current image."] = "Chụp và lưu ảnh đang xem.", ["No video to capture. Check camera power and cables."] = "Chưa có hình để chụp. Kiểm tra nguồn và cáp camera.",
            ["Video and camera controls are ready."] = "Hình ảnh và điều khiển camera đã sẵn sàng.",
            ["Check device power and cables, and close other camera applications. The app retries automatically."] = "Kiểm tra nguồn, cáp thiết bị và đóng phần mềm khác đang sử dụng camera. App sẽ tự thử lại.",
            ["The camera adjusts focus automatically."] = "Camera tự điều chỉnh độ nét.",
            ["Waiting for the camera. Check device power and cables."] = "Đang chờ camera sẵn sàng. Kiểm tra nguồn và cáp thiết bị.",
            ["Hold or resume the camera image."] = "Giữ hoặc tiếp tục hình từ camera.", ["Waiting for the camera."] = "Đang chờ camera sẵn sàng.",
            ["Turn the selected light channel on or off."] = "Bật hoặc tắt kênh sáng đã chọn.",
            ["The light controller is not ready. Check power and cables; the app retries automatically."] = "Bộ đèn chưa sẵn sàng. Kiểm tra nguồn và cáp; app sẽ tự tìm lại.",
            ["Turn the filter motor on or off."] = "Bật hoặc tắt motor kính lọc.",
            ["Motor controller not found. Check device power and cables."] = "Chưa tìm thấy bộ điều khiển motor. Kiểm tra nguồn và cáp thiết bị.",
            ["Drag to adjust zoom."] = "Kéo để thay đổi độ phóng đại.",
            ["Preparing the camera. Check device power and cables."] = "Camera đang được chuẩn bị. Kiểm tra nguồn và cáp thiết bị.",
            ["Select another channel to switch lighting; the previous channel turns off first."] = "Chọn kênh khác để chuyển sáng; app tắt kênh cũ trước.",
            ["Select a light channel, then tap Turn selected light on."] = "Chọn kênh sáng rồi nhấn Bật đèn đã chọn.",
            ["Template not configured. Save settings with the actual equipment before applying it."] = "Cấu hình mẫu chưa thiết lập. Cần lưu thông số với thiết bị thực tế trước khi áp dụng.",
            ["Select a saved work profile, then tap Apply."] = "Chọn cấu hình công việc đã lưu rồi nhấn Áp dụng.",
            ["This is a template. Adjust settings with the actual equipment, then save it."] = "Đây là cấu hình mẫu. Chỉnh thông số với thiết bị thực tế rồi lưu để sử dụng.",
            ["Camera controls are ready."] = "Điều khiển camera đã sẵn sàng.", ["Camera controls disconnected."] = "Đã ngắt điều khiển camera.",
            ["Zoom adjusted."] = "Đã điều chỉnh độ phóng đại.", ["Autofocus enabled."] = "Đã bật lấy nét tự động.", ["Manual focus enabled."] = "Đã bật lấy nét tay.",
            ["Focus adjusted."] = "Đã điều chỉnh lấy nét.", ["Image held."] = "Đã giữ hình.", ["Video resumed."] = "Đã tiếp tục hình.",
            ["White balance updated."] = "Đã cập nhật cân bằng trắng.", ["Camera settings applied."] = "Đã áp dụng điều chỉnh camera.",
            ["Image saved. Tap the thumbnail to review."] = "Đã lưu ảnh. Chạm ảnh thu nhỏ để xem lại.", ["Image opened for editing."] = "Đã mở ảnh để chỉnh sửa.",
            ["Capture list updated."] = "Đã cập nhật ảnh chụp.", ["Storage preferences saved."] = "Đã lưu tùy chọn lưu ảnh.",
            ["All-lights-off requested."] = "Đã gửi yêu cầu tắt tất cả đèn.", ["Filter motor on requested."] = "Đã yêu cầu bật motor kính lọc.",
            ["Filter motor off requested."] = "Đã yêu cầu tắt motor kính lọc.", ["Camera busy. Please wait a moment."] = "Camera đang xử lý. Vui lòng chờ trong giây lát.",
            ["Camera not ready. Check power and cables; the app reconnects automatically."] = "Camera chưa sẵn sàng. Kiểm tra nguồn và cáp thiết bị; ứng dụng sẽ tự kết nối lại.",
            ["Camera could not apply the adjustment. Check that it is ready, then retry."] = "Camera chưa thực hiện được điều chỉnh. Kiểm tra thiết bị sẵn sàng và thử lại.",
            ["Lights or motor not ready. Check power and cables; the app will find the device automatically."] = "Bộ đèn hoặc motor chưa sẵn sàng. Kiểm tra nguồn và cáp; app sẽ tự tìm thiết bị.",
            ["Light controller not ready. The app is finding the device automatically."] = "Bộ đèn chưa sẵn sàng. Ứng dụng đang tự tìm thiết bị.",
            ["Apply a saved profile"] = "Áp dụng cấu hình đã lưu", ["Configure and save the template with the actual equipment first."] = "Cấu hình mẫu cần được thiết lập và lưu với thiết bị thực tế.",
            ["Template not configured. Adjust and save it with the actual equipment before applying it."] = "Cấu hình mẫu chưa được thiết lập. Chỉnh thông số và lưu cấu hình với thiết bị thực tế trước khi áp dụng.",
            ["Preparing the camera. Please wait until it is ready."] = "Camera đang được chuẩn bị. Vui lòng chờ thiết bị sẵn sàng.",
            ["Language"] = "Ngôn ngữ", ["Capture saved"] = "Đã lưu ảnh", ["Tap to review"] = "Chạm để xem",
            ["Turn all light channels off. This button always stays outside the scrolling area."] = "Tắt toàn bộ kênh đèn. Nút này luôn nằm ngoài vùng cuộn.",
            ["Quick capture profile"] = "Cấu hình chụp nhanh", ["Review the latest saved image"] = "Xem ảnh vừa lưu",
            ["Review the latest image and compare images"] = "Xem ảnh mới nhất và so sánh ảnh",
            ["White light"] = "Ánh sáng trắng", ["UV 365 nm"] = "UV 365 nm", ["Infrared 870 nm"] = "Hồng ngoại 870 nm",
            ["Direct white light"] = "Ánh sáng trắng hướng thẳng", ["Left oblique white light"] = "Trắng xiên trái", ["Right oblique white light"] = "Trắng xiên phải",
            ["Backlit white light"] = "Trắng chiếu ngược", ["Coaxial white light"] = "Trắng đồng trục",
            ["870 nm left oblique"] = "870 nm xiên trái", ["870 nm right oblique"] = "870 nm xiên phải", ["870 nm backlight"] = "870 nm chiếu ngược",
            ["Save the selected light, zoom, exposure and white balance. Configure templates before applying them."] = "Lưu nguồn sáng, mức phóng đại, phơi sáng và cân bằng trắng đang chọn. Cấu hình mẫu cần được thiết lập trước khi áp dụng.",
            ["1. Power on the device and open the app; video and controls prepare automatically.\n2. Select a light and tap Turn selected light on when needed.\n3. Adjust zoom or tap Autofocus.\n4. Tap Capture to save; open Photos to review, zoom and compare.\n5. Each display can choose its own page and images."] = "1. Bật nguồn thiết bị và mở app; hình ảnh và điều khiển tự chuẩn bị.\n2. Chọn nguồn sáng rồi nhấn Bật đèn đã chọn khi cần.\n3. Điều chỉnh phóng đại hoặc nhấn Tự lấy nét.\n4. Nhấn Chụp ảnh để lưu; mở Ảnh chụp để xem lại, phóng to và so sánh.\n5. Mỗi màn có thể chọn trang và ảnh xem riêng.",
            ["Zoom changes the area being viewed. Autofocus adjusts sharpness; manual focus is in Adjust. Hold image pauses the camera image and Resume video restores live viewing. Exposure and white balance adjust the brightness and color of the sample."] = "Phóng đại để thay đổi vùng quan sát. Tự lấy nét giúp camera điều chỉnh độ nét; lấy nét tay nằm trong Điều chỉnh. Giữ hình dừng hình ảnh từ camera, Tiếp tục hình khôi phục xem trực tiếp. Phơi sáng và cân bằng trắng giúp điều chỉnh độ sáng và màu của mẫu.",
            ["Username"] = "Tên đăng nhập", ["Password"] = "Mật khẩu", ["Remember me"] = "Ghi nhớ đăng nhập", ["Login"] = "Đăng nhập",
            ["Login to continue"] = "Đăng nhập để tiếp tục", ["Invalid username or password."] = "Tên đăng nhập hoặc mật khẩu không đúng.",
            ["Minimize window"] = "Thu nhỏ cửa sổ", ["Close application"] = "Đóng ứng dụng",
            ["Switch to Vietnamese"] = "Chuyển sang tiếng Việt", ["Switch to English"] = "Chuyển sang tiếng Anh",
            ["Select this channel. If another light is active, it is switched off first."] = "Chọn kênh sáng này. App tắt kênh đang bật trước khi chuyển.",
            ["Decrease Zoom"] = "Giảm phóng đại", ["Increase Zoom"] = "Tăng phóng đại", ["Live camera video"] = "Hình ảnh camera trực tiếp",
            ["🔄 Switch camera"] = "🔄 Đổi camera", ["Switch camera"] = "Chuyển camera"
        });
    }

    public static void Register(IReadOnlyDictionary<string, string> labels)
    {
        foreach (var (english, vietnamese) in labels)
        {
            EnToVi.TryAdd(english, vietnamese);
            ViToEn.TryAdd(vietnamese, english);
        }
    }

    public static bool TryLabel(string text, out string translated)
    {
        if (Language == "en")
        {
            if (ViToEn.TryGetValue(text, out translated!)) return true;
            if (EnToVi.ContainsKey(text)) { translated = text; return true; }
        }
        else
        {
            if (EnToVi.TryGetValue(text, out translated!)) return true;
            if (ViToEn.ContainsKey(text)) { translated = text; return true; }
        }
        translated = text;
        return false;
    }

    public static string Text(string text)
    {
        if (TryLabel(text, out var translated)) return translated;
        foreach (var (vi, en) in Prefixes)
        {
            var source = Language == "en" ? vi : en;
            if (text.StartsWith(source, StringComparison.Ordinal))
                return (Language == "en" ? en : vi) + Text(text[source.Length..]);
        }
        var match = Regex.Match(text, @"^(\d+) (?:ảnh • Mỗi màn có thể xem ảnh riêng|images • Each display can review independently)$");
        if (match.Success) return match.Groups[1].Value + (Language == "en" ? " images • Each display can review independently" : " ảnh • Mỗi màn có thể xem ảnh riêng");
        return text;
    }

    private static readonly (string Vi, string En)[] Prefixes =
    {
        ("Mẫu • ", "Template • "), ("Đang bật: ", "Light on: "), ("Đang chờ xác nhận: ", "Awaiting confirmation: "),
        ("Đã chọn: ", "Selected: "), ("Đã yêu cầu bật: ", "On requested: "), ("Đã yêu cầu tắt: ", "Off requested: "),
        ("Đã lưu cấu hình '", "Saved profile '"), ("Đã áp dụng cấu hình '", "Applied profile '")
    };

    public static void LocalizeTree(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject dependency) continue;
            if (child is FrameworkElement element)
            {
                if (element is TextBlock text) text.Text = Text(text.Text);
                else if (element is ContentControl control && control.Content is string content
                    && element is not ComboBoxItem { Tag: "vi" or "en" }) control.Content = Text(content);
                if (element.ToolTip is string tip) element.ToolTip = Text(tip);
                var name = AutomationProperties.GetName(element);
                if (!string.IsNullOrEmpty(name)) AutomationProperties.SetName(element, Text(name));
            }
            LocalizeTree(dependency);
        }
    }
}
