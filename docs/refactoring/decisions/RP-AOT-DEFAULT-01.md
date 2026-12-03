---
id: RP-AOT-DEFAULT-01
order: 1530
summary: |-
  Zip phát hành dùng PhotoReview.exe bản Native AOT, giữ bản R2R trong fallback/; CI bắt buộc job publish-aot (phương án B của NOWPF-AOT-LOCAL-TRIAL). Chủ dự án duyệt bằng việc merge PR này.
---

# RP-AOT-DEFAULT-01 - phát hành AOT mặc định, R2R dự phòng

Theo phương án B của [NOWPF-AOT-LOCAL-TRIAL](NOWPF-AOT-LOCAL-TRIAL.md). **Trạng thái: CHỜ CHỦ DỰ ÁN DUYỆT (merge PR = duyệt).**

## Thay đổi

- `release.yml`: publish R2R và AOT (`-RequireAot`), kiểm cả hai bằng `verify-release.ps1 -Smoke`, zip gồm AOT ở gốc và R2R trong `fallback/`.
- `ci.yml`: job `publish-aot` bỏ `continue-on-error` và nằm trong `build-test-publish`, nên commit hỏng AOT không được gắn tag.

## Kiểm trên máy thật (2026-12-03, desktop ẩn, SDK 10.0.401 ép runtime 10.0.15 và 10.0.404)

Smoke; ZoomPrompt, Settings, Recovery, Diagnostics; đổi cài đặt, Apply, mở lại; 9 ảnh RAW CC0 (gồm Leica M8 DNG qua `libraw.dll`); trên bản sao ảnh:
Move, Undo Move, Copy, Recycle, Undo Recycle (R2R cho cùng kết quả, journal đều Committed).

## Chưa kiểm / điều kiện còn lại

- Chưa có người dùng thử vài ngày; Benchmark, BatchReview, kiểm tra cập nhật chưa chạy trên AOT.
- NW-5 trên máy rảnh đã đo ở [perf 2026-10-14](../perf/2026-10-14-gate3-measure.md) (AOT đạt); chưa đo lại.
- Job `publish-aot` giờ chặn merge: nếu runner mất MSVC, mọi PR đỏ.

## Hoàn tác

Revert PR. Không đổi định dạng dữ liệu hay cấu hình.
