---
id: IMG-STALE-CACHE-FILL
order: 1811
summary: |-
  Giới hạn lấp đầy whole-folder (90% ngân sách) giờ cắt bỏ preview của thư mục/box cũ một lần trước khi kết luận cache đã đầy: `IPreloadTarget.TrimStaleCache(entries, box)` (mặc định 0), `PreviewImageService` xoá entry có path ngoài catalog hiện tại hoặc box khác box hiện tại (entry Original của thư mục đang mở được giữ). Scheduler gọi tối đa một lần cho mỗi cặp (snapshot thư mục, box). Test: `PreloadStaleCacheFillTests` (cache 95% chỉ chứa preview chết: trước = 10 ảnh cửa sổ, sau = 299 ảnh), `PreviewImageServiceTrimStaleTests`. Trạng thái: CHƯA XÁC NHẬN.
---

# IMG-STALE-CACHE-FILL (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Tổng byte của cache (`CacheBytes`) tính cả preview của thư mục/box đã đóng, nên sau khi xem vài thư mục hoặc resize cửa sổ, scheduler dừng nạp ảnh xa dù RAM đang bị preview vô dụng giữ.

## 2. Đã làm

Giới hạn lấp đầy whole-folder (90% ngân sách) giờ cắt bỏ preview của thư mục/box cũ một lần trước khi kết luận cache đã đầy: `IPreloadTarget.TrimStaleCache(entries, box)` (mặc định 0), `PreviewImageService` xoá entry có path ngoài catalog hiện tại hoặc box khác box hiện tại (entry Original của thư mục đang mở được giữ). Scheduler gọi tối đa một lần cho mỗi cặp (snapshot thư mục, box). Test: `PreloadStaleCacheFillTests` (cache 95% chỉ chứa preview chết: trước = 10 ảnh cửa sổ, sau = 299 ảnh), `PreviewImageServiceTrimStaleTests`.

Khi scheduler chạm giới hạn 90% ở ảnh ngoài cửa sổ 32/8, `TrimStaleCache` giải phóng entry không còn khớp được; chỉ khi vẫn đầy mới dừng. Không đụng gì khi cache chưa đầy (quay lại thư mục cũ vẫn nóng nếu còn chỗ).

## 3. Cách hoàn tác

Xoá lời gọi `_target.TrimStaleCache` trong `PreloadScheduler` (mất lợi ích, test đỏ); phương thức mặc định của interface không ảnh hưởng fake khác. Hoặc revert commit này.
