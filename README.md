# SendLocal

Gửi file và thư mục giữa các máy Windows trong cùng mạng nội bộ. File đi thẳng từ máy này sang máy kia,
không qua Internet, **không nén và không chuyển đổi**: file nhận được giống file gốc từng byte.

## Cách dùng

1. Mở `SendLocal.exe` trên cả hai máy (cùng Wi-Fi hoặc cùng mạng LAN). Không cần cài gì thêm.
2. Lần đầu Windows hỏi về tường lửa: chọn **Allow** cho mạng **Private**.
3. Kéo thả file/thư mục vào cửa sổ, chọn máy nhận, bấm **Gửi**.
4. Máy nhận bấm **Nhận**. File mặc định nằm ở `Downloads\SendLocal`.

Không thấy máy kia? Nhập IP hiển thị ở ô "Máy này" của máy nhận. Nếu vẫn không được, kiểm tra SendLocal có được
phép trong Windows Firewall không (TCP 47821, UDP 47820), và router có bật "AP/Client isolation" không.

## Đảm bảo dữ liệu nguyên vẹn

- Truyền đúng các byte gốc; mỗi file có mã SHA-256, máy nhận tính lại và so sánh.
- Chỉ file khớp mã mới xuất hiện trong thư mục nhận. File dở dang hoặc sai mã bị xóa.
- Giữ tên, cấu trúc thư mục, file ẩn, thư mục rỗng, ngày tạo và ngày sửa của file.
- Không ghi đè: file trùng tên được lưu thành `ten (1).ext`.
- Symlink/junction không được gửi; ứng dụng báo số lượng đã bỏ qua.

Không giữ: quyền truy cập NTFS, alternate data streams, thuộc tính ẩn/chỉ đọc. Bị ngắt giữa chừng thì phải gửi lại
file đang dở, chưa có tiếp tục từ chỗ cũ.

## Bảo mật

- Mọi lần nhận đều phải bấm đồng ý. Chỉ chấp nhận địa chỉ mạng riêng.
- Kết nối mã hóa TLS. Khi chọn máy từ danh sách, chứng chỉ phải khớp mã thiết bị mà máy đó đã phát trong mạng.
  Khi nhập IP bằng tay thì không có bước đối chiếu này. Tên máy do bên kia tự khai, nên hãy xem cả địa chỉ IP trước khi bấm nhận.
- Đường dẫn từ máy gửi được kiểm tra để không thể ghi ra ngoài thư mục nhận.

## Mã nguồn

| Thư mục | Nội dung |
| --- | --- |
| `src/SendLocal.Core` | Tìm máy, giao thức truyền, ghi file an toàn. Không phụ thuộc giao diện. |
| `src/SendLocal.App` | Giao diện WPF. |
| `tests/SendLocal.Tests` | Test truyền file qua loopback, gồm các trường hợp lỗi và đường dẫn độc hại. |

Cần .NET 10 SDK:

```powershell
dotnet test
./build.ps1   # tạo publish/SendLocal.exe
```

Giao thức được mô tả trong `src/SendLocal.Core/Protocol.cs`.
