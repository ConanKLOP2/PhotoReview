---
id: STARTUP-LANG-SCAN-LAUNCH
order: 1802
summary: |-
  Bốn tối ưu nhỏ ở đường khởi động/mở thư mục, không đổi hành vi: (S2) catalog ngôn ngữ được đọc song song với settings (PrefetchCatalogs) thay vì nối tiếp sau store.Load; (S3) quét thư mục lọc theo TÊN tệp (span) bằng FileSystemEnumerable, tệp bị loại không tạo FileInfo/chuỗi đường dẫn, và FolderLoadCoordinator phân loại ảnh/sidecar trong một lượt, bỏ dictionary firstByPath; (S5) CaptureGroupBuilder.Build thoát sớm không cấp phát khi thư mục không có cả JPEG lẫn RAW; (S6) ShellLaunch.Parse bỏ stat thừa và ExistingPaths chỉ tính khi được hỏi. Trạng thái: CHƯA XÁC NHẬN.
---

# STARTUP-LANG-SCAN-LAUNCH - bốn tối ưu khởi động nhỏ (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Đã làm và đo

- S2: `LanguageLoader.ReadSnapshot` + `Load(code, culture, snapshot)`; `LocalizationService.PrefetchCatalogs` (Lazy, chạy trên pool) được gọi trước `store.Load()` trong `ShellStartup`;
  `Load` đầu tiên dùng snapshot (0 lần đọc lại), `Reload` đọc tệp mới. Test đếm `GetFileStat`: 3 -> 0 sau snapshot.
- S3: `IFileSystem.EnumerateFilesWithStatByName` (mặc định bọc bản đường dẫn; `PhysicalFileSystem` ghi đè bằng `FileSystemEnumerable`, cùng tuỳ chọn như `DirectoryInfo.EnumerateFiles`).
  Test: cùng đường dẫn + stat; cấp phát ít hơn một nửa bản FileInfo trên thư mục 75% tệp phụ.
- S5: `Build` quét không cấp phát (`ImageFileTypes.IsJpegPath/IsRawPath` dạng span) rồi thoát nếu thiếu một loại. Test: 20k đường dẫn .jpg cấp phát < 4 KB (trước ~1 MB trong list + khoá/bucket/dictionary).
- S6: `ShellLaunch.Parse` một lượt (hạt giống Func fileExists/directoryExists); 1 đối số tệp = tối đa 2 stat (trước 4+).
- Chưa đo thời gian thực (chỉ đếm gọi/cấp phát).

## 2. Cách hoàn tác

Revert commit: các hàm cũ vẫn còn (`EnumerateFilesWithStat`, `LanguageLoader.Load(code, culture)`).
