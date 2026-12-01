---
id: RP-LOW-ITEMS-01
order: 1510
summary: |-
  Decided option A for all three (Rust P-467), CHUA XAC NHAN: no code change. Single Copy keeps an unobserved destination for Recovery, the UNC link-target issue is Rust-only, TurboJPEG keeps ScanLimit + StopOnWarning.
---

# RP-LOW-ITEMS-01 - ba mục thấp giống nhau ở C# và Rust

Nguồn: rà soát đa tác tử khi port sang Rust (repo `PhotoReview-rs`, quyết định P-467).

**Trạng thái (2026-12-01): CHỌN A (giữ nguyên) cho cả ba, CHƯA XÁC NHẬN bởi chủ dự án.** Không đổi mã.

| # | Mục | Phương án B (làm cứng) | Lý do chọn A |
|---|---|---|---|
| 1 | Copy đơn lẻ để lại đích nó vừa tạo khi `GetFileStat` sau copy thất bại (`FileActionService.ExecuteCoreAsync`, `copiedStat`) | Xóa tệp đích dù không quan sát được | Quy tắc R01a/b cố ý cấm xóa tệp không quan sát được (có thể là tệp lạ xuất hiện giữa chừng); tệp đủ dung lượng được để Recovery phán đoán, như mọi lỗi sau copy khác |
| 2 | Liên kết/junction trỏ tới đường dẫn UNC bị giải thành đường dẫn tương đối theo cwd | Chuẩn hóa đích UNC | Chỉ là lỗi của bản Rust tự giải liên kết; C# dùng `.NET ResolveLinkTarget` trả đường dẫn tuyệt đối, nên không bị. Việc còn lại thuộc repo Rust |
| 3 | Giải mã TurboJPEG không đặt trần pixel/bộ nhớ cho bộ nhớ hệ số nội bộ của libjpeg (`TurboJpegDecoder.cs` chỉ đặt ScanLimit và StopOnWarning) | Thêm trần | Cần số liệu đo trên ảnh thật lớn (ảnh 100+ MP hợp lệ) để chọn trần mà không từ chối ảnh thật; tải trọng đầu vào là ảnh của chính người dùng. Nên mở mục riêng với đo đạc nếu cần |

## Phương án nếu chủ dự án muốn B

Mỗi mục là một PR nhỏ riêng; (3) cần đo trước. Không đổi định dạng journal hay cấu hình.
