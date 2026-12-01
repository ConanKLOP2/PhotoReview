---
id: RP-SETTINGS-HARDEN-01
order: 1500
summary: |-
  Implemented in part, CHUA XAC NHAN (Rust P-466): (1) the newer-build backup just made is never pruned when the clock moved back, (4) Persist is serialized. (2) Save success while config.json is kept in memory only and (3) lossy UTF-8 decode stay as they are (option A).
---

# RP-SETTINGS-HARDEN-01 - bốn hành vi của `SettingsStore` khớp C# gốc

Nguồn: rà soát đa tác tử khi port sang Rust (repo `PhotoReview-rs`, quyết định P-466). Cả bốn hành vi giống hệt C# trước thay đổi này.

**Trạng thái (2026-12-01): ĐÃ CÀI (1) và (4), GIỮ NGUYÊN (2) và (3), CHƯA XÁC NHẬN bởi chủ dự án.** Mỗi mục đổi lại được bằng một PR nhỏ.

| # | Hành vi | Quyết định | Lý do |
|---|---|---|---|
| 1 | Dọn bản sao lưu `config.json.newer-*` có thể xóa chính bản vừa tạo khi đồng hồ lùi (sắp xếp theo dấu thời gian) | **Sửa**: bản vừa tạo luôn được giữ, các bản cũ tranh `MaxNewerBackups - 1` chỗ còn lại | Mất đúng bản sao lưu vừa làm là mất dữ liệu cấu hình của bản mới hơn; sửa rẻ, không đổi định dạng |
| 2 | `Save()` báo thành công trong khi `_keepCorruptFile` chỉ giữ cài đặt trong RAM | **Giữ (A)** | Đã ghi cảnh báo vào log; báo lỗi cho UI cần đổi `Save` thành kết quả hoặc ném lỗi, đụng nhiều chỗ gọi; ngược lại bảo vệ tệp hỏng duy nhất quan trọng hơn. Đề xuất sau: hiện một thông báo một lần |
| 3 | `ReadAllText` giải mã UTF-8 sai thành U+FFFD, lần Save sau ghi U+FFFD trở lại | **Giữ (A)** | `IFileSystem.ReadAllText` dùng chung cho nhiều chỗ; chỉ chạm tệp cấu hình đã hỏng bytes; đường phục hồi cấu hình hỏng (sao lưu bản `.corrupt-`) đã có. Gắn với P-04 |
| 4 | `Persist` không tuần tự hóa nên `Current` có thể khác tệp trên đĩa | **Sửa**: `lock` quanh toàn bộ `Persist` (sự kiện `Changed` vẫn ngoài khóa) | Hai `Save` đua nhau để lại `Current` ≠ tệp; khóa rẻ, không có đường gọi ngược vào khóa |

## Phương án cho (2) và (3) nếu chủ dự án muốn sửa

(2) B: `Save` ném `IOException` khi `_keepCorruptFile` (UI hiện lỗi), hoặc trả `SaveResult`. Ưu: người dùng biết cài đặt không được lưu. Nhược: đổi hợp đồng `Save`, nhiều lời gọi phải xử lý.
(3) B: đọc bytes và giải mã UTF-8 nghiêm ngặt trong `SettingsStore.Load`, byte sai coi như tệp hỏng (đi đường backup `.corrupt-`). Ưu: không bao giờ ghi U+FFFD. Nhược: một byte lỗi làm cả cấu hình về mặc định (có sao lưu).

## Đã làm và kiểm thử

`SettingsStore.cs`: lọc bản vừa tạo khỏi danh sách dọn; `Skip(MaxNewerBackups - 1)`; `Persist` bọc `lock (_persistGate)`. Test mới trong `SettingsStoreSaveAfterNewerVersionLoadTests`:
`Save_WhenOlderBackupsHaveFutureStamps_KeepsTheNewBackupAndTheTwoNewestOlderOnes` (đột biến bỏ lọc làm test đỏ) và `Save_Concurrently_CurrentMatchesTheFileOnDisk`
(kiểm tra hồi quy ngẫu nhiên: không chứng minh được bằng đột biến vì cuộc đua phụ thuộc lịch luồng).

## Ảnh hưởng tới bản Rust

(1) và (4) khớp phương án B của Rust nếu Rust cài. Cần đồng bộ mốc spec (SYNC-LEDGER.md, repo Rust).
