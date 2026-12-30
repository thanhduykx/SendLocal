using System.Net.Sockets;
using System.Security.Authentication;

namespace SendLocal.Core;

/// <summary>A failure whose message is ready to be shown to the user.</summary>
public sealed class TransferException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Turns any failure raised by a transfer into a sentence the user can act on.</summary>
    public static string Describe(Exception error) => error switch
    {
        TransferException e => e.Message,
        OperationCanceledException => "Quá thời gian chờ, máy bên kia không phản hồi.",
        SocketException => "Không kết nối được. Kiểm tra máy kia đã mở SendLocal và Windows Firewall đã cho phép.",
        AuthenticationException => "Không thiết lập được kết nối mã hóa với máy bên kia.",
        EndOfStreamException => "Máy bên kia đã ngắt kết nối giữa chừng.",
        IOException { InnerException: SocketException } => "Mất kết nối với máy bên kia.",
        UnauthorizedAccessException e => $"Không có quyền truy cập: {e.Message}",
        IOException e => $"Lỗi đọc/ghi file: {e.Message}",
        _ => $"Lỗi không mong đợi: {error.Message}",
    };
}
