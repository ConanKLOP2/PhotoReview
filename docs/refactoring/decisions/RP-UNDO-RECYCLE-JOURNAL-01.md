---
id: RP-UNDO-RECYCLE-JOURNAL-01
order: 1520
summary: |-
  Implemented, CHUA XAC NHAN (option B, Rust P-464): undoing a single Recycle is journaled Prepared -> Committed/Failed as a one-member undo group before the Recycle Bin is touched.
---

# RP-UNDO-RECYCLE-JOURNAL-01 - Undo Recycle đơn lẻ không ghi journal

Nguồn: rà soát đa tác tử khi port sang Rust (repo `PhotoReview-rs`, quyết định P-464).

**Trạng thái (2026-12-01): ĐÃ CÀI phương án B theo khuyến nghị, CHƯA XÁC NHẬN bởi chủ dự án** (đổi lại được bằng một PR nếu chọn A).

## Hiện trạng trước thay đổi

Nhánh Recycle đơn lẻ của `UndoService.UndoLastAsync` gọi `IRecycleBin.TryRestore` rồi kiểm tra tệp đã về chưa, không ghi dòng journal nào (Undo Move đơn lẻ và Undo nhóm thì có).
Nếu tiến trình chết giữa lúc khôi phục và bước kiểm chứng, không còn dấu vết để lần khởi động sau hay cửa sổ Recovery phán đoán.

## Các phương án

| | Thay đổi | Ưu | Nhược |
|---|---|---|---|
| A | Giữ nguyên | Không đổi hành vi; khớp bản Rust hiện tại | Không có dấu vết khi chết giữa chừng |
| B | Ghi Prepared (một thành viên, `Undo = true`, kiểu nhóm) trước `TryRestore`; Committed khi tệp thật sự về; Failed khi không về | Dùng đúng hình dạng Reconcile/Recovery đã xử lý cho Undo-Recycle nhóm (R15, W2-FA-02) nên không cần trạng thái journal mới; journal không ghi được thì từ chối Undo trước khi chạm thùng rác, giống Undo nhóm | Một Undo thất bại (ví dụ thùng rác đã dọn) để lại một dòng Failed trong Recovery, như Undo nhóm đang làm; thêm vài lần ghi journal mỗi Undo |
| C | B nhưng dòng riêng kiểu đơn lẻ (`Undo = true`, không nhóm) | Journal gọn hơn | Phải dạy `RecoveryFileCheck`, `RecoveryRetryService`, `OperationJournal.ReconcileOne` về Undo-Recycle đơn lẻ: nếu quên thì "thử lại" sẽ Recycle lại đúng tệp người dùng muốn khôi phục |

## Khuyến nghị

Phương án B (kiểu nhóm một thành viên): hạ rủi ro vì chỉ dùng đường mã đã có test cho Undo-Recycle nhóm.

## Đã làm

`UndoService.UndoLastAsync`, nhánh Recycle đơn lẻ: `JournalTransaction` với `JournalEntry(Recycle, Prepared, Undo: true, GroupId, GroupMembers: [thành viên])`; `BeginAsync` lỗi thì trả "Hoàn tác thất bại" không gọi thùng rác; không về thì `tx.Fail`
(giữ `_lastUndoAction` để thử lại); về thì `MarkMutationCompleted` + `Commit` (Commit lỗi không hủy việc đã làm). Từ chối "tệp khác đang ở đường dẫn gốc" vẫn xảy ra TRƯỚC khi ghi journal.
Test: `UndoSingleRecycleJournalTests` (5 trường hợp); đột biến bỏ `BeginAsync` làm 4/5 đỏ.

## Ảnh hưởng tới bản Rust

Bản Rust (`file_actions/undo.rs` quanh dòng 811-838) giống C# cũ. Cần đồng bộ mốc spec (SYNC-LEDGER.md, repo Rust) và golden của journal Undo.
