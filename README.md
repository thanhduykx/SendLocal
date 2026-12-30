# SendLocal

Gửi file giữa các máy Windows và điện thoại trong cùng mạng Wi-Fi/LAN, **giữ nguyên chất lượng gốc**.

File đi thẳng giữa hai thiết bị: không qua Internet, không qua máy chủ trung gian, không nén ảnh hay video, không giới hạn dung lượng.

> **English:** SendLocal sends files between Windows PCs and phones over your local network, byte for byte, with SHA-256 checks.
> Phones need no app: scan a QR code and use the browser. The interface is in Vietnamese.

## Tính năng

- **Máy tính ↔ máy tính:** các máy đang mở SendLocal tự hiện trong danh sách, chọn rồi gửi.
- **Máy tính ↔ điện thoại:** điện thoại không cần cài app, chỉ cần quét mã QR và dùng trình duyệt.
- **Luôn hỏi trước khi nhận:** hiện tên file, dung lượng, máy gửi và ảnh xem trước (tối đa 4 ảnh, video hoặc tài liệu). Chưa bấm **Nhận** thì chưa ghi gì vào ổ đĩa.
- **Kiểm tra dữ liệu bằng SHA-256:** file sai mã hoặc dở dang bị xóa, không lẫn với file tốt.
- **Gửi cả thư mục:** giữ cấu trúc thư mục, file ẩn, thư mục rỗng và ngày sửa của file.
- **Không ghi đè:** file trùng tên được lưu thành `ten (1).jpg`.

## Tải về

**[Tải SendLocal.exe](https://github.com/thanhduykx/SendLocal/releases/latest/download/SendLocal.exe)** (khoảng 70 MB, Windows 10 hoặc 11, bản 64-bit)

Chỉ có một file, mở lên là chạy, không cần cài đặt. Lần đầu mở, Windows có thể hỏi:

- **SmartScreen cảnh báo:** exe chưa có chữ ký số. Bấm **More info → Run anyway**. Muốn chắc file không bị thay đổi thì so mã SHA-256
  ở [trang phát hành](https://github.com/thanhduykx/SendLocal/releases/latest) với kết quả của lệnh `Get-FileHash .\SendLocal.exe`.
- **Tường lửa:** chọn **Allow** cho mạng **Private**, nếu không máy khác sẽ không gửi tới được.

Muốn tự tạo exe từ mã nguồn, xem [Dành cho người phát triển](#dành-cho-người-phát-triển).

## Cách dùng

### Gửi giữa hai máy tính

1. Mở SendLocal trên cả hai máy, cùng một mạng. Đặt tên dễ nhận ra ở ô **Máy này** (ví dụ "Lan - Kế toán") rồi nhấn Enter;
   các máy khác thấy tên mới sau vài giây.
2. Kéo thả file hoặc thư mục vào cửa sổ.
3. Chọn máy nhận trong khung **Gửi tới**, bấm **Gửi**.
4. Máy kia bấm **Nhận**. File được lưu vào `Downloads\SendLocal`, đổi được trong app.

### Kết nối điện thoại (làm một lần)

1. Trên máy tính, bấm **Kết nối điện thoại**.
2. Quét mã QR bằng camera điện thoại. Trang SendLocal mở trong trình duyệt.
3. Thêm trang vào màn hình chính. Lần sau chỉ cần chạm biểu tượng, miễn là SendLocal đang mở trên máy tính.

### Điện thoại gửi sang máy tính

1. Trên trang, bấm **Chọn ảnh, video, file**.
2. Trên máy tính, bấm **Nhận**.

Mất Wi-Fi hoặc khóa màn hình giữa chừng thì trang tự gửi tiếp từ chỗ dừng, miễn là trang chưa bị đóng.

### Máy tính gửi sang điện thoại

1. Mở trang SendLocal trên điện thoại. Điện thoại sẽ hiện trong khung **Gửi tới** trên máy tính.
2. Thêm file, chọn điện thoại, bấm **Gửi**.
3. Trên điện thoại, bấm **Tải về**, hoặc **Tải tất cả** để lấy một file zip.

## Giữ ảnh gốc khi gửi từ điện thoại

SendLocal gửi đúng dữ liệu nhận được từ trình duyệt, nhưng điện thoại có thể tự sửa ảnh trước đó:

| Điện thoại | Có thể xảy ra | Cách tránh |
| --- | --- | --- |
| iPhone | Ảnh HEIC bị đổi sang JPEG | Trong khung chọn ảnh, bấm **Tùy chọn** rồi chọn **Hiện tại** |
| Android | Ảnh bị bỏ vị trí GPS | Chọn ảnh từ ứng dụng **Files (Tệp)** thay vì khung chọn ảnh |

## Xử lý sự cố

| Vấn đề | Cách xử lý |
| --- | --- |
| Không thấy máy kia trong danh sách | Nhập IP hiện ở ô **Máy này** của máy nhận vào ô nhập IP |
| Vẫn không kết nối được | Cho phép SendLocal trong Windows Firewall; tắt "AP isolation" hoặc "Client isolation" trong router |
| Điện thoại không mở được trang | Kiểm tra điện thoại cùng Wi-Fi và SendLocal đang mở trên máy tính |
| Trang đã lưu trên điện thoại không còn vào được | IP của máy tính đã đổi: quét lại mã QR. Đặt IP cố định cho máy tính trong router để tránh |

SendLocal dùng các cổng TCP 47821 (gửi giữa máy tính), UDP 47820 (tìm máy) và TCP 47822 (trang cho điện thoại).

## Giới hạn

- Giữa hai máy tính, bị ngắt giữa chừng thì phải gửi lại file đang dở.
- Khi điện thoại tải về, trình duyệt không đối chiếu SHA-256.
- Không giữ quyền truy cập NTFS, alternate data streams và thuộc tính ẩn/chỉ đọc. File từ điện thoại không có ngày tạo gốc.
- Symlink và junction không được gửi; app báo số lượng đã bỏ qua.

## Bảo mật

- Chỉ chấp nhận kết nối từ địa chỉ mạng riêng.
- **Giữa hai máy tính:** kết nối mã hóa TLS. Khi chọn máy từ danh sách, app kiểm tra đúng thiết bị đã hiện trong mạng; khi nhập IP bằng
  tay thì không có bước này. Tên máy do bên gửi tự đặt, nên hãy xem cả địa chỉ IP trước khi bấm **Nhận**.
- **Trang cho điện thoại dùng HTTP, không mã hóa.** Đừng dùng trên Wi-Fi công cộng cho file nhạy cảm.
- Địa chỉ trang chứa một mã bí mật. Ai có địa chỉ này và ở cùng mạng đều tải được file bạn đang chia sẻ. Bấm **Đổi mã** để chặn các
  điện thoại cũ. Trang chỉ bắt đầu chạy sau lần đầu bạn bấm **Kết nối điện thoại**.
- Ảnh xem trước là bản JPEG nhỏ, được gửi trước khi người nhận trả lời, nên họ thấy nó dù sau đó bấm **Từ chối**.
- Tên file từ máy gửi được kiểm tra để không thể ghi ra ngoài thư mục nhận.

## Dành cho người phát triển

Viết bằng C# trên .NET 10: WPF cho giao diện, ASP.NET Core Kestrel cho trang điện thoại.

| Thư mục | Nội dung |
| --- | --- |
| [`src/SendLocal.Core`](src/SendLocal.Core) | Tìm máy, giao thức truyền, ghi file an toàn; không phụ thuộc giao diện |
| [`src/SendLocal.Web`](src/SendLocal.Web) | Máy chủ web và trang cho điện thoại |
| [`src/SendLocal.App`](src/SendLocal.App) | Giao diện Windows |
| [`tests/SendLocal.Tests`](tests/SendLocal.Tests) | Test truyền file, gồm mất kết nối, dữ liệu hỏng và đường dẫn độc hại |

Cần [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) và [Git](https://git-scm.com/downloads):

```powershell
git clone https://github.com/thanhduykx/SendLocal.git
cd SendLocal
dotnet test
powershell -ExecutionPolicy Bypass -File .\build.ps1   # tạo publish\SendLocal.exe
```

Giao thức giữa hai máy tính được mô tả trong [`Protocol.cs`](src/SendLocal.Core/Protocol.cs).

## Giấy phép

[MIT](LICENSE): được dùng, sửa và chia sẻ tự do, miễn là giữ lại thông báo bản quyền.

Thư viện bên thứ ba đi kèm trong exe: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
