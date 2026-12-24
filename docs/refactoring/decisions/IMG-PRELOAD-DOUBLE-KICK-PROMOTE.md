---
id: IMG-PRELOAD-DOUBLE-KICK-PROMOTE
order: 1815
summary: |-
  Chỉ làm phần (a): `BoundedLruCache.TryPeek` (không đẩy lên đầu LRU) và `IPreloadTarget.PeekCachedPreview` (mặc định = lookup cũ); scheduler dùng nó cho mọi lần dò cache (vòng chọn ứng viên, kiểm tra trước decode, kiểm tra sau decode) và `CachedPreviewBytes` của `PreviewImageService` cũng không promote. Trước: mỗi lượt quét đi từ gần ra xa nên ảnh sát người xem thành LRU cũ nhất. Test `PreloadPeekProbeTests` (0 lần dùng lookup promote). Phần (b) bỏ tăng version thừa, (c) cache chuỗi path chuẩn hoá, (d) bỏ qua lượt xa: CHƯA làm vì chạm RV-I12/TryExitRun, cần test đồng thời riêng. Trạng thái: CHƯA XÁC NHẬN.
---

# IMG-PRELOAD-DOUBLE-KICK-PROMOTE (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Scheduler dò từng ảnh của thư mục bằng lookup có promote, làm đảo thứ tự evict.

## 2. Đã làm

Chỉ làm phần (a): `BoundedLruCache.TryPeek` (không đẩy lên đầu LRU) và `IPreloadTarget.PeekCachedPreview` (mặc định = lookup cũ); scheduler dùng nó cho mọi lần dò cache (vòng chọn ứng viên, kiểm tra trước decode, kiểm tra sau decode) và `CachedPreviewBytes` của `PreviewImageService` cũng không promote. Trước: mỗi lượt quét đi từ gần ra xa nên ảnh sát người xem thành LRU cũ nhất. Test `PreloadPeekProbeTests` (0 lần dùng lookup promote). Phần (b) bỏ tăng version thừa, (c) cache chuỗi path chuẩn hoá, (d) bỏ qua lượt xa: CHƯA làm vì chạm RV-I12/TryExitRun, cần test đồng thời riêng.

Dò bằng peek; ảnh được promote chỉ khi viewer thật sự dùng nó.

## 3. Cách hoàn tác

Đổi các lời gọi `PeekCachedPreview` trong `PreloadScheduler` về `TryGetCachedPreview`. Hoặc revert commit này.
