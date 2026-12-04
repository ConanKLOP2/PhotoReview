# ADR 0011: Gỡ bản WPF cũ, chỉ còn shell Win32 + Direct2D (WP-37)

- **Trạng thái:** Accepted (chủ dự án yêu cầu sau khi đã được nêu hệ quả; WP-37). Thay [ADR 0002](0002-ui-framework.md) (giữ WPF) và phần "hai exe" của [ADR 0010](0010-win32-direct2d-shell.md).
- **Phạm vi:** mã nguồn, test, công cụ, CI và đóng gói của PhotoReview.

## Bối cảnh

Từ [RELEASE-SHELL-ONLY](../refactoring/decisions/RELEASE-SHELL-ONLY.md) gói phát hành chỉ còn `PhotoReview.exe` (Win32 + Direct2D). Bản WPF vẫn nằm trong repo, vẫn build và test ở mọi PR, và mỗi thay đổi hành vi UI phải đúng ở hai nơi hoặc được ghi là khác biệt, dù không người dùng nào nhận bản WPF từ release.

## Quyết định

1. Xoá bốn project: `PhotoReview.App` (WPF), `PhotoReview.Imaging.Wpf`, `PhotoReview.App.WpfWindows`, `PhotoReview.Shell.WpfBridge`; cùng project test `PhotoReview.Shell.WpfBridge.Tests` và các test chỉ kiểm mã WPF. Test chạm hành vi dùng chung được chuyển sang project còn lại. Icon chuyển sang `src/PhotoReview.Shell.Win32/Assets/`.
2. Không đổi định dạng dữ liệu người dùng. Giá trị `DecoderBackend = "Wpf"` đã lưu vẫn đọc được, không bị ghi lại, và được phục vụ bằng WIC Direct (NE-8, INV-12).
3. Không đổi tên required check `build-test-publish` và `repo-checks`. Golden dùng chung (`tests/Fixtures/golden`) giữ nguyên.
4. Công cụ chỉ chạy được trên bản WPF bị gỡ: harness perf session trong `Benchmark.Cli` (`--perf-session`, `--ui-next-probe`, `--preload-bench`), tuỳ chọn `-IncludeWpf` của `publish-release.ps1`/`verify-release.ps1`, luật XAML/theme trong Architecture.Tests. `verify-release.ps1` luôn cấm các tệp WPF trong gói.
5. Một số project test vẫn bật `UseWPF` để dùng WPF làm bộ đối chiếu độc lập (pixel, viewport) cho mã không WPF. Không project nào trong `src/` hay `tools/` được bật `UseWPF` (luật `NoProductOrToolProjectUsesWpf`).

## Hệ quả

- Không còn bản WPF để so sánh hành vi hoặc hiệu năng. Muốn dựng lại phải lấy từ lịch sử git (commit master cuối cùng còn WPF: `42f78121`); đảo ngược thay đổi này tốn công.
- Lệnh build cục bộ đổi sang `src/PhotoReview.Shell.Win32/PhotoReview.Shell.Win32.csproj`; exe là `PhotoReview.exe` trong `src/PhotoReview.Shell.Win32/bin/Release/net10.0-windows/`.
- Liên kết "Open with" cũ trỏ tới `PhotoReview.App.exe` không tự chuyển; người dùng chạy lại script trong `deploy/` khi muốn trỏ sang `PhotoReview.exe`.
- JPEG có ICC profile hỏng: decoder WPF từng bỏ qua profile, `WicDirectDecoder` từ chối. Bản phát hành (shell) vốn đã như vậy; test tương ứng được đánh dấu `Skip` chờ quyết định.
- Tham số `WpfFallbackDecoder` của hợp đồng C-16 còn lại (shell truyền `null`); đổi tên hoặc bỏ nó là việc tiếp theo.
