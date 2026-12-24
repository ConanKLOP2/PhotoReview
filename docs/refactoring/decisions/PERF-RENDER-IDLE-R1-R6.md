---
id: PERF-RENDER-IDLE-R1-R6
order: 1821
summary: |-
  Giảm việc thừa của khung hình và lúc rỗi, không đổi tốc độ duyệt ảnh: (R1) khung lẻ không còn khởi động luồng vblank ưu tiên Highest chạy 1,5 s và mỗi khung chỉ hỏi IDisplayClock tối đa một lần; (R2) VBlankEstimator không cấp phát mỗi vblank; (R3) PresentationPrefetcher chỉ chạy lượt thử lại khi còn thiếu hàng xóm, nối từng lượt thay vì 3 timer dựng sẵn; (R4) hẹn giờ auto-hide thức dậy đúng hạn chót bằng một System.Threading.Timer thay vì đánh thức đồng hồ khung mỗi chu kỳ làm tươi; (R5) WM_MOUSEMOVE xa mọi nút không còn SendMessage TTM_RELAYEVENT; (R6) ShellOverlay.Update bỏ qua model bằng giá trị, không yêu cầu khung. Trạng thái: CHƯA XÁC NHẬN.
---

# PERF-RENDER-IDLE-R1-R6 - bớt CPU/việc nền ở lớp vẽ và overlay (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo phân tích, chờ chủ dự án duyệt).

## 1. Vấn đề

Phân tích CPU/RAM/rỗi tìm ra sáu chỗ lãng phí (không phải chỗ cần để duyệt nhanh): luồng vblank Highest-priority sống 1,5 s sau mỗi khung lẻ; mảng cấp phát mỗi vblank; ba lượt prefetch thử lại (stat file) dù hàng xóm đã có trong cache; auto-hide giữ đồng hồ khung nhịp 60-144 Hz suốt thời gian chờ; mỗi lần chuột di chuyển gửi SendMessage sang tooltip; Update overlay luôn vẽ lại khung dù model không đổi.

## 2. Đã làm

- R1: `TimerFrameClock.Schedule` không hỏi `IDisplayClock` cho khung rỗi (không có khung trong chu kỳ vừa qua) hay khi chu kỳ cố định; `FrameTick.Timing` dùng lại nhịp lần hỏi cuối thay vì gọi lần hai. Luồng vblank chỉ khởi động từ khung liên tiếp thứ hai. Test đếm lời gọi `GetTiming` (trước: 2 cho mỗi khung; sau: 0 cho khung lẻ, 1 cho mỗi khung của chuỗi).
- R2: `VBlankEstimator.Compute` dùng `stackalloc`; test đo `GC.GetAllocatedBytesForCurrentThread` (trước: 816 000 B / 1000 lần `Add`; sau: 0). Bản ghi `Published` mỗi vblank (32 B) chưa đổi: luồng nay hiếm khi sống.
- R3: `PresentationPrefetcher` nối lượt thử lại từng cái một và chỉ hẹn lượt kế khi lượt này còn thiếu hàng xóm (trước: 4 lượt/3 timer/12 stat mỗi lần điều hướng dù cache đủ; sau: 1 lượt/0 timer/3 stat).
- R4: `FrameDelayTimer` nhận `IWakeTimer` (production: `UiWakeTimer`, một `System.Threading.Timer` dùng lại, đăng lên UI thread); không đăng ký `Frame` và không `RequestFrame` khi đếm. `Start` khi đang chạy chỉ đặt lại hạn chót (bỏ Stop+Start ở `NoteInfoActivity`). Không có factory (test) thì giữ hành vi theo khung cũ. Chỉ ảnh hưởng người bật auto-hide (mặc định tắt).
- R5: `TooltipRelayGate` trong `NativeTooltipHost`: chỉ chuyển WM_MOUSEMOVE khi con trỏ trong một vùng tool hoặc vừa rời một vùng (để tip ẩn); tin nhắn khác vẫn chuyển như cũ.
- R6: `ShellOverlay.Update` thoát sớm khi `OverlayModel` bằng giá trị với model cũ.

## 3. Rủi ro / ghi chú

Khung lẻ đầu tiên sau khi rỗi vẽ ngay như trước (không đổi); chu kỳ làm tươi chỉ được học từ khung liên tiếp thứ hai nên lần đầu dùng 60 Hz mặc định (chỉ ảnh hưởng cách phân loại "rỗi"). Hẹn giờ auto-hide thức dậy theo ms của Timer (có thể sớm tối đa ~1 ms): `FrameDelayTimer` hẹn lại phần còn lại.

## 4. Cách hoàn tác

Revert commit này (các thay đổi độc lập theo tệp; R4 có thể tắt riêng bằng cách bỏ `WakeTimerFactory` trong `ShellMainWindow.Overlay.cs`, khi đó auto-hide quay về đếm theo khung).
