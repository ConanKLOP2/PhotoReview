---
id: STARTUP-CACHE-HOUSEKEEPING
order: 1803
summary: |-
  Dọn dẹp cache lúc khởi động không còn tranh đĩa với ảnh đầu: sweep tệp "legacy" (*.png, *.png.meta) của thư mục cache preview chạy tới khi xong rồi ghi tệp đánh dấu legacy-cleaned-v1.marker, các lần mở sau không duyệt lại; dọn tệp *.tmp mồ côi (preview + thumbnail) lùi 20 giây sau khi khởi động. "Clear Cache" vẫn quét legacy ngay (bỏ qua tệp đánh dấu). Trạng thái: CHƯA XÁC NHẬN.
---

# STARTUP-CACHE-HOUSEKEEPING - hoãn/giảm quét thư mục cache lúc mở app (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Mỗi lần mở, `PreviewImageService` duyệt thư mục cache (tới 4 GB, hàng nghìn tệp .pv4) 3 lần (`*.png`, `*.png.meta`, `*.tmp`) và `ThumbnailCache` thêm một lần, song song với đọc/giải mã ảnh đầu (ưu tiên 1: tối thiểu I/O đĩa).

## 2. Đã làm

- Sweep legacy chỉ chạy khi chưa có `legacy-cleaned-v1.marker`; ghi tệp đánh dấu khi cả hai lượt chưa chạm trần 5000 tệp (nếu chạm trần thì lần sau tiếp tục). Tên tệp không khớp `*.pv4`/`*.tmp` nên prune/clear không đụng tới.
- `DiskCacheStore.RunAfterStartupDelay` (20 s, `StartupCleanupDelay` có thể đặt 0 cho test) bao việc dọn tệp tạm; test dùng ModuleInitializer đặt 0.
- Từ lần mở thứ hai: 2 lần duyệt thư mục cache preview ít hơn (3 -> 1, và 1 lần đó lùi 20 s); thumbnail 1 lần lùi 20 s.

## 3. Kiểm chứng

`PreviewImageServiceMutationTests`: sweep xong thì có tệp đánh dấu và một tệp .png thêm sau đó không bị xoá ở lần dựng kế tiếp; test dọn legacy/ClearDisk cũ vẫn xanh. Mutation (bỏ kiểm tra tệp đánh dấu) làm test đỏ.

## 4. Cách hoàn tác

Revert commit; xoá tệp `legacy-cleaned-v1.marker` trong thư mục cache nếu muốn sweep lại.
