---
id: NOWPF-WP37-REMOVE-WPF
order: 1600
summary: |-
  WP-37: đã gỡ bản WPF cũ (chủ dự án yêu cầu, ADR 0011); còn mở: JPEG có ICC hỏng không giải mã được, shell không chọn được ô compare bằng bàn phím, tham số C-16 WpfFallbackDecoder, vài hành vi khởi động chưa có test (CHƯA XÁC NHẬN).
---

# NOWPF-WP37-REMOVE-WPF - gỡ bản WPF cũ

Quyết định: [ADR 0011](../../adr/0011-remove-wpf.md). Việc gỡ do chủ dự án yêu cầu sau khi được nêu hệ quả (khó đảo ngược, mất bản WPF để so sánh, lệnh build cục bộ và test thay đổi). Các chi tiết dưới đây được làm theo khuyến nghị, trạng thái **CHƯA XÁC NHẬN**.

## Chi tiết đã chọn

- Giữ giá trị settings `DecoderBackend = "Wpf"` (phục vụ bằng WIC Direct, không ghi lại).
- Giữ `PhotoReview.TestSupport.Windows` và `UseWPF` ở vài project test để làm bộ đối chiếu; `src/` và `tools/` không còn WPF.
- Golden (`tests/Fixtures/golden`) giữ nguyên làm tham chiếu đóng băng cho shell; không ghi lại.
- Harness perf session của `Benchmark.Cli` (chạy trên `MainWindow` WPF) bị gỡ; `PhotoReview.PerfAnalysis` giữ lại để đọc dữ liệu cũ.

## Test đã bổ sung ở bước hoàn tất

Hành vi khởi động trước đây chỉ test qua `App.xaml.cs` nay có test shell: nhánh khởi động journal (từ chối prompt, không có lỗi, reconcile ném), lần mở thứ hai không được trả lời, `FailStartup` khi dialog ném hoặc chưa có services, `LogUnhandledForced`, giới hạn lỗi vòng lặp UI, thông báo settings đã sửa, `FolderOwnership`, bật/tắt log khi đổi settings, shell nối `ViewportSizeSource`/dispose `PreloadController`, `ViewportImageSurface.Capture`, backend đăng ký của composition root thật, cảnh báo khi Import settings phải sửa giá trị. Test đọc golden viewport nay đỏ (không còn tự `Skip`) khi thiếu file. Thay đổi production duy nhất là hai seam trong `ShellStartup` (`FallbackTaskDialogs`, `LogUnhandledForced` thành `internal`).

## Việc còn mở

1. **JPEG có ICC profile hỏng:** `WicDirectDecoder` ném `NotSupportedException`, ảnh không hiển thị (TurboJpeg cũng chuyển file có ICC sang WIC). Mã decoder và composition của shell không đổi so với trước WP-37, tức bản phát hành đã như vậy. Khuyến nghị: thử lại không áp color transform khi profile hỏng, rồi bỏ `Skip` ở `DamagedIccProfileTests.DamagedProfile_StillDecodes`.
2. **Compare bằng bàn phím:** bản WPF cho Tab tới ô compare rồi Enter/Space để chọn; shell chỉ chọn bằng chuột (`TrySelectCompareAt`).
3. **Khác biệt nhỏ khác của cửa sổ phụ shell so với test WPF đã xoá** (không có test tương đương): tên accessibility cho mọi ô nhập, ô ClickZoom luôn bật, nút kiểm tra cập nhật bị khoá khi đang kiểm tra, đổi ngôn ngữ tại chỗ ở Recovery/Diagnostics/BatchReview/ActionProfiles, "double-click khi đã Fit / sau khi pan thật" chỉ được phủ một phần.
4. **C-16:** tham số `WpfFallbackDecoder` luôn là `null`; bỏ hoặc đổi tên ở một PR sửa hợp đồng riêng.
5. **Test còn thiếu:** hook toàn tiến trình `AppDomain.UnhandledException`/`UnobservedTaskException` (không gỡ được nên không bật trong test), `OverlayFitSurface.Capture`, log khởi động (DIAG MODE, args, `ForceLog`/`InstanceLabel` từ env), `UiLanguage`/`localization.Mode`, prefetch Explorer lúc khởi động, dispose coalescer/nhả instance lock trong `Cleanup`, dòng trạng thái khi lệnh lỗi trên cửa sổ thật (`ReportActionFailed`), vị trí cuộn khi swap ảnh gốc trên cửa sổ thật, vài nhánh nhỏ của `Win32SecondaryWindowPort`/`NativeDialog`/`NativeWindowPlacement`.
6. **Perf event `DispatcherLongOp`/`DiagMode`:** Core vẫn định nghĩa và `PerfAnalysis` vẫn đọc, shell không phát. `RenderFrameTrace` còn test nhưng không còn nơi dùng.
7. **Dọn dẹp sau:** `ToolPathGuard.EnsureCacheDirectory`/`ClaimCacheDirectory` chỉ còn test gọi; `--startup-probe` vẫn nhận `--wpf` (đo exe WPF của release cũ).
8. **`uninstall -Variant Wpf`** xoá cả khoá verb thư mục `PhotoReview`, là khoá mà Settings > Explorer integration của shell ghi (hành vi có từ trước; script đã ghi chú bật lại).
9. **`SessionWriterSettle` (test):** `FlushAsync` + `WhenIdleAsync` không bảo đảm file đã ghi khi save vượt ngân sách 2 s. Đây là nguyên nhân phù hợp với mã nguồn của hai test đỏ ngẫu nhiên, nhưng **chưa được chứng minh** bằng log của writer.
