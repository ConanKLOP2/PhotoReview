---
id: IMG-PERSIST-PRIORITY-DROP
order: 1816
summary: |-
  Hàng đợi persist đĩa dùng `BoundedChannelFullMode.Wait` (với `DropWrite`, `TryWrite` trả true và bỏ ảnh âm thầm); preview gặp hàng đợi đầy được ghi danh tính (key, đường dẫn, epoch; tối đa 4096, không giữ bitmap) vào `_persistDeferred`, worker rảnh lấy lại bitmap từ cache RAM (bỏ qua nếu đã bị evict, đã có file, hoặc sai epoch) và ghi nốt, kể cả khi tắt. Đo: 60 preview với 2 worker bị giữ lại = 18 file .pv4 trước, 60 sau (`PreviewImageServicePersistDeferredTests`). Chưa làm: hạ ưu tiên thread mã hoá (BelowNormal) vì worker chạy trên thread pool. Trạng thái: CHƯA XÁC NHẬN.
---

# IMG-PERSIST-PRIORITY-DROP (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Preview vượt hàng đợi 16 không bao giờ vào cache đĩa; phiên sau phải đọc lại file gốc.

## 2. Đã làm

Hàng đợi persist đĩa dùng `BoundedChannelFullMode.Wait` (với `DropWrite`, `TryWrite` trả true và bỏ ảnh âm thầm); preview gặp hàng đợi đầy được ghi danh tính (key, đường dẫn, epoch; tối đa 4096, không giữ bitmap) vào `_persistDeferred`, worker rảnh lấy lại bitmap từ cache RAM (bỏ qua nếu đã bị evict, đã có file, hoặc sai epoch) và ghi nốt, kể cả khi tắt. Đo: 60 preview với 2 worker bị giữ lại = 18 file .pv4 trước, 60 sau (`PreviewImageServicePersistDeferredTests`). Chưa làm: hạ ưu tiên thread mã hoá (BelowNormal) vì worker chạy trên thread pool.

Cache đĩa đầy đủ hơn mà RAM ngoài ngân sách không tăng; ghi thêm chỉ khi worker đã hết việc trong hàng đợi chính.

## 3. Cách hoàn tác

Đưa `FullMode` về `DropWrite` và bỏ `_persistDeferred`. Hoặc revert commit này.
