---
id: IMG-LOH-STREAM-BUFFER
order: 1814
summary: |-
  `WicDirectDecoder` mở nguồn với bộ đệm FileStream 64 KiB (`StreamBufferBytes`) thay vì 1 MiB (mảng LOH zero-init cho từng ảnh); `TurboJpegDecoder.ReadAllBytes` và `RawDecoder.ReadPreviewRange` dùng `GC.AllocateUninitializedArray` (mảng được ghi đè hoàn toàn hoặc ném lỗi). Đo: bộ nhớ cấp phát mỗi lần decode WicDirect 1034 KiB (đỏ) xuống dưới 512 KiB (`WicDirectAllocationTests`). Gợi ý chưa làm: ArrayPool cho nguồn đọc toàn file. Trạng thái: CHƯA XÁC NHẬN.
---

# IMG-LOH-STREAM-BUFFER (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Mỗi decode WIC cấp một bộ đệm 1 MiB trên LOH; nạp whole-folder 1900 ảnh = khoảng 2 GB lưu lượng LOH, kéo gen2 GC nền.

## 2. Đã làm

`WicDirectDecoder` mở nguồn với bộ đệm FileStream 64 KiB (`StreamBufferBytes`) thay vì 1 MiB (mảng LOH zero-init cho từng ảnh); `TurboJpegDecoder.ReadAllBytes` và `RawDecoder.ReadPreviewRange` dùng `GC.AllocateUninitializedArray` (mảng được ghi đè hoàn toàn hoặc ném lỗi). Đo: bộ nhớ cấp phát mỗi lần decode WicDirect 1034 KiB (đỏ) xuống dưới 512 KiB (`WicDirectAllocationTests`). Gợi ý chưa làm: ArrayPool cho nguồn đọc toàn file.

Bộ đệm nhỏ hơn ngưỡng LOH (85,000 byte); SequentialScan vẫn cho OS read-ahead. Số syscall đọc tăng nhẹ, chưa đo trên NAS.

## 3. Cách hoàn tác

Đặt `StreamBufferBytes` lại 1024 * 1024. Hoặc revert commit này.
