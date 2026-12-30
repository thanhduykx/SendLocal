# SendLocal

Gửi file và thư mục giữa các máy Windows, và giữa máy Windows với điện thoại, trong cùng mạng nội bộ. File đi thẳng từ máy này sang máy kia,
không qua Internet, **không nén và không chuyển đổi**: file nhận được giống file gốc từng byte.

## Giữa hai máy tính

1. Mở `SendLocal.exe` trên cả hai máy (cùng Wi-Fi hoặc cùng mạng LAN). Không cần cài gì thêm.
2. Lần đầu Windows hỏi về tường lửa: chọn **Allow** cho mạng **Private**.
3. Kéo thả file/thư mục vào cửa sổ, chọn máy nhận, bấm **Gửi**.
4. Máy nhận bấm **Nhận**. File mặc định nằm ở `Downloads\SendLocal`.

Không thấy máy kia? Nhập IP hiển thị ở ô "Máy này" của máy nhận.
Nếu vẫn không được, kiểm tra SendLocal có được phép trong Windows Firewall không (TCP 47821, UDP 47820), và router có bật
"AP/Client isolation" không.

## Với điện thoại

Điện thoại không cần cài app, chỉ cần Chrome (hoặc Safari) và cùng Wi-Fi.

1. Trên máy tính bấm **Kết nối điện thoại**, quét mã QR bằng camera điện thoại.
2. Gửi vào máy tính: trên trang, bấm **Chọn ảnh, video, file**, rồi bấm **Nhận** trên máy tính.
3. Gửi sang điện thoại: điện thoại đang mở trang sẽ hiện trong khung "Gửi tới". Thêm file, chọn điện thoại, bấm **Gửi**, rồi bấm
   **Tải về** trên điện thoại.

Chỉ cần quét mã một lần: thêm trang vào màn hình chính của điện thoại, lần sau chạm biểu tượng là vào, miễn là SendLocal đang mở
trên máy tính. Địa chỉ chứa IP của máy tính, nên phải quét lại nếu IP đổi (đặt IP cố định cho máy tính trong router để tránh việc này).

Mất Wi-Fi hoặc khóa màn hình giữa chừng thì trang tự gửi tiếp từ chỗ dừng, miễn là trang chưa bị đóng.

Trang gửi đúng dữ liệu mà hệ điều hành đưa cho trình duyệt, nhưng chính điện thoại có thể sửa ảnh trước đó:

- **Android** có thể bỏ vị trí GPS khi chọn bằng khung chọn ảnh. Hãy chọn từ ứng dụng Files (Tệp).
- **iPhone** có thể đổi HEIC sang JPEG. Trong khung chọn ảnh, bấm Tùy chọn và chọn "Hiện tại", hoặc lưu ảnh vào Tệp rồi chọn từ đó.

## Đảm bảo dữ liệu nguyên vẹn

- Truyền đúng các byte gốc; mỗi file (hoặc mỗi đoạn 4 MB khi gửi từ điện thoại) có mã SHA-256, máy nhận tính lại và so sánh.
  Riêng khi điện thoại tải về, trình duyệt chỉ kiểm tra đủ dung lượng, không đối chiếu SHA-256.
- Chỉ file khớp mã mới xuất hiện trong thư mục nhận. File dở dang hoặc sai mã bị xóa.
- Giữ tên, cấu trúc thư mục, file ẩn, thư mục rỗng, ngày tạo và ngày sửa của file.
- Không ghi đè: file trùng tên được lưu thành `ten (1).ext`.
- Symlink/junction không được gửi; ứng dụng báo số lượng đã bỏ qua.

Không giữ: quyền truy cập NTFS, alternate data streams, thuộc tính ẩn/chỉ đọc. Giữa hai máy tính, bị ngắt
giữa chừng thì phải gửi lại file đang dở. Trình duyệt không cho biết ngày tạo, nên file từ điện thoại chỉ giữ ngày sửa.

## Bảo mật

- Chỉ chấp nhận địa chỉ mạng riêng. Mọi lần nhận, từ máy tính hay điện thoại, đều phải bấm **Nhận**; trước đó
  không có gì được ghi vào ổ đĩa.
- Giữa hai máy tính, kết nối mã hóa TLS. Khi chọn máy từ danh sách, chứng chỉ phải khớp mã thiết bị mà máy đó đã phát trong mạng.
  Khi nhập IP bằng tay thì không có bước đối chiếu này. Tên máy do bên kia tự khai, nên hãy xem cả địa chỉ IP trước khi bấm nhận.
- Trang cho điện thoại chưa chạy cho đến lần đầu bạn bấm **Kết nối điện thoại**; từ đó nó chạy mỗi khi SendLocal mở. Địa chỉ trang
  chứa một mã ngẫu nhiên cố định: ai có mã và ở cùng mạng đều tải được các file đang chia sẻ mà không cần hỏi. Bấm **Đổi mã** để chặn các điện thoại cũ. Trang dùng HTTP, **không mã hóa**, vì chứng chỉ tự ký sẽ khiến trình duyệt chặn; đừng dùng
  trên Wi-Fi công cộng cho file nhạy cảm.
- Đường dẫn từ máy gửi được kiểm tra để không thể ghi ra ngoài thư mục nhận.

## Mã nguồn

| Thư mục | Nội dung |
| --- | --- |
| `src/SendLocal.Core` | Tìm máy, giao thức truyền, ghi file an toàn. Không phụ thuộc giao diện. |
| `src/SendLocal.Web` | Máy chủ web và trang cho điện thoại. |
| `src/SendLocal.App` | Giao diện WPF. |
| `tests/SendLocal.Tests` | Test truyền file qua loopback, gồm các trường hợp lỗi và đường dẫn độc hại. |

Cần .NET 10 SDK:

```powershell
dotnet test
./build.ps1   # tạo publish/SendLocal.exe
```

Giao thức giữa hai máy tính được mô tả trong `src/SendLocal.Core/Protocol.cs`.
