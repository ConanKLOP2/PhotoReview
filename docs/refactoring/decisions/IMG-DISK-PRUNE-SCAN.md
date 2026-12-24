---
id: IMG-DISK-PRUNE-SCAN
order: 1812
summary: |-
  Prune cache đĩa của `DiskCacheStore` giờ hạ xuống 90% hạn mức (low-water mark) khi vượt quota, thay vì dừng ngay dưới quota. Trước đó cache đã đầy kích hoạt một lần quét + sắp xếp toàn thư mục (hàng nghìn file .pv4) cho gần như mỗi preview ghi. Đo: 50 lần ghi tại quota = 50 lần quét đầy đủ trước, sau <= 5 (`DiskCacheStoreLowWaterTests`). `PruneDirectory` công khai giữ nguyên hành vi. Trạng thái: CHƯA XÁC NHẬN.
---

# IMG-DISK-PRUNE-SCAN (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

`PruneDirectory` chỉ xoá đến khi `total <= maxBytes`, nên preview kế tiếp lại vượt quota và lặp lại quét O(N) + OrderBy trên pool thread.

## 2. Đã làm

Prune cache đĩa của `DiskCacheStore` giờ hạ xuống 90% hạn mức (low-water mark) khi vượt quota, thay vì dừng ngay dưới quota. Trước đó cache đã đầy kích hoạt một lần quét + sắp xếp toàn thư mục (hàng nghìn file .pv4) cho gần như mỗi preview ghi. Đo: 50 lần ghi tại quota = 50 lần quét đầy đủ trước, sau <= 5 (`DiskCacheStoreLowWaterTests`). `PruneDirectory` công khai giữ nguyên hành vi.

Thêm overload nội bộ với `targetBytes`; `RunPrunePass` truyền 90% quota. Dư địa đĩa tạm thời tới 10% quota bị xoá sớm hơn (LRU vẫn theo LastAccessTime).

## 3. Cách hoàn tác

Đổi `PruneLowWaterBytes` trả `maxBytes`. Hoặc revert commit này.
