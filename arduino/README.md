# Arduino controller cho H08 Multispectral

Sketch này nhận các lệnh Serial từ ứng dụng theo định dạng:

- `LED,365,ON`
- `LED,WHITE_DIRECT,OFF`
- `LED,ALL,OFF`

## Cấu hình mặc định
- Baudrate: 115200
- Ứng dụng hiện tại dùng 20 ID đèn:
  - `365`, `373`, `385`, `400`, `450`, `470`, `505`, `530`, `590`, `700`
  - `870`, `950`, `WHITE_DIRECT`, `870_LEFT`, `WHITE_LEFT`, `870_RIGHT`, `WHITE_RIGHT`, `870_BACK`, `WHITE_BACK`, `WHITE_COAXIAL`
- Các ID này đã được map tới các chân pin trong file sketch.

## Firmware chính
- Dùng `H08_Controller/H08_Controller.ino` cho hệ thống đầy đủ.
- Board khuyến nghị: Arduino Mega 2560.
- 20 kênh đèn dùng D22 đến D41; motor dùng D42.
- Firmware luôn tắt kênh cũ trước khi bật kênh mới, nên tối đa chỉ có một đèn hoạt động.
- `LightController.ino` là bản chỉ điều khiển đèn trên D2 đến D21, không có motor.

## Cách nối
- Nối mỗi chân điều khiển đến transistor/relay/driver phù hợp.
- Nếu dùng đèn LED trực tiếp, hãy thêm resistor 220Ω ~ 330Ω.
- Nếu dùng relay active-low, đổi các hằng `LED_ON_LEVEL`, `LED_OFF_LEVEL`, `MOTOR_ON_LEVEL` và `MOTOR_OFF_LEVEL` tương ứng.

## Cách nạp
1. Mở file `H08_Controller/H08_Controller.ino` trong Arduino IDE.
2. Chọn đúng loại board và cổng COM.
3. Nạp chương trình.
4. Mở app. Ứng dụng tự dò cổng và baud bằng `PING`, chỉ nhận bộ đèn sau phản hồi `OK,PONG`, `OK,H08_CONTROLLER_READY` hoặc `OK,H08_CONTROLLER`. Khi dò, app không gửi lệnh bật đèn hay motor.

Giao diện vận hành ẩn cấu hình kết nối. Kỹ thuật viên có thể dùng `Ctrl+Shift+F12` để mở hoặc đóng các bảng kết nối và nhật ký. Khi mở các bảng này, quá trình tự dò tạm dừng.
