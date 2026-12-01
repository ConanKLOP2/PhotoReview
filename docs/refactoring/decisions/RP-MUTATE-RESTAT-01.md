---
id: RP-MUTATE-RESTAT-01
order: 1480
summary: |-
  Implemented, CHUA XAC NHAN (option B, Rust P-463): single and group Move and Copy re-stat the source right before the mutation and refuse a file that was replaced or removed since the preflight (Failed, VerifySizeChanged or source-missing).
---

# RP-MUTATE-RESTAT-01 - Move/Copy không kiểm tra lại nguồn sau preflight

Nguồn: rà soát đa tác tử khi port sang Rust (repo `PhotoReview-rs`, quyết định P-463; phần Recycle của nhóm đã sửa ở P-462 (1)).

**Trạng thái (2026-12-01): ĐÃ CÀI phương án B theo khuyến nghị, CHƯA XÁC NHẬN bởi chủ dự án** (đổi lại được bằng một PR nếu chủ dự án chọn A).

## Hiện trạng trước thay đổi

`FileActionService` đo kích thước và giờ ghi của nguồn ở bước preflight, ghi dòng Prepared với đúng hai số đó rồi mới `Move`/`TryCopyNew`.
Giữa preflight và thao tác, một tệp khác có thể đã thay nguồn (người dùng lưu đè từ trình chỉnh sửa, đồng bộ đám mây). Move/Copy khi đó
di chuyển hoặc sao chép tệp MỚI nhưng nhật ký vẫn ghi tệp CŨ; Undo và Recovery so sánh với dấu vân tay cũ nên báo sai. Đơn lẻ: `FileActionService.ExecuteCoreAsync`;
nhóm: vòng lặp thành viên trong `ExecuteGroupAsync`.

## Các phương án

| | Thay đổi | Ưu | Nhược |
|---|---|---|---|
| A | Giữ nguyên | Không rủi ro hồi quy; giống bản Rust trước P-463 | Tệp bị thay giữa chừng vẫn bị di chuyển/sao chép dưới nhãn của tệp cũ |
| B | Stat lại ngay trước thao tác; lệch kích thước hoặc giờ ghi thì ném `VerifySizeChanged`, mất thì ném lỗi nguồn không còn | Không bao giờ chạm vào tệp khác với tệp đã chọn; cùng cách với Rust P-462; 1 lần stat thêm cho mỗi tệp | Cửa sổ race còn lại chỉ là vài lệnh giữa stat và Move (không loại bỏ hẳn); thêm một dòng Failed (Recovery) khi nguồn bị đổi |
| C | Khóa tệp (mở với `FileShare.None`) suốt thao tác | Đóng hẳn cửa sổ race | Di chuyển/sao chép bằng API shell không giữ được khóa; đổi cách làm cả luồng; có thể chặn trình chỉnh sửa của người dùng |

## Khuyến nghị

Phương án B: rẻ, đúng bất biến "chỉ chạm vào tệp đã được kiểm tra", không đổi định dạng journal.

## Đã làm

`VerifySourceUnchanged` (so khớp chính xác vì cùng một volume; đổi tên chỉ hoa/thường dùng `CaseOnlyRename.StatAs`) gọi ngay sau `BeginAsync` ở nhánh đơn lẻ
và ngay đầu mỗi vòng lặp thành viên ở nhánh nhóm (trước khi thành viên được tính là đang chạy, nên bù trừ chỉ hoàn lại các thành viên đã xong).
Recycle đơn lẻ và nhóm giữ nguyên như C# gốc (P-462 là quyết định riêng của bản Rust).
Test: `MutationRestatTests` (10 trường hợp: đơn lẻ/nhóm, Move/Copy, nguồn bị thay, chỉ đổi giờ ghi, bị xóa, không đổi). Đột biến bỏ hai lời gọi làm 7/10 test đỏ.

## Ảnh hưởng tới bản Rust

Hành vi Move/Copy của C# trùng với phương án B của Rust (nếu Rust cài B). Cần đồng bộ mốc spec (SYNC-LEDGER.md, repo Rust) và chạy lại golden.
