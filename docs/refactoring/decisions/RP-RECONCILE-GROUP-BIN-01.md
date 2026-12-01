---
id: RP-RECONCILE-GROUP-BIN-01
order: 1490
summary: |-
  Implemented, CHUA XAC NHAN (option B, Rust P-465): a Prepared group Recycle is reconciled like a single one (P-331): every member whose source is gone must be in the Recycle Bin unless it was a permanent delete. The single permanent delete was already fixed in #542.
---

# RP-RECONCILE-GROUP-BIN-01 - reconcile nhóm Recycle tin "nguồn đã mất" mà không hỏi thùng rác

Nguồn: rà soát đa tác tử khi port sang Rust (repo `PhotoReview-rs`, quyết định P-465). Hai ý của P-465:
(1) Recycle đơn lẻ có cờ `Permanent` mà nguồn đã mất bị đánh Failed `PendingUnconfirmed`: **đã sửa ở #542** (`OperationJournal.ReconcileOne` bỏ qua hỏi thùng rác khi `Permanent == true`).
(2) Nhóm Recycle chỉ tin "nguồn đã mất": **sửa ở PR này**.

**Trạng thái (2026-12-01): ĐÃ CÀI phương án B theo khuyến nghị, CHƯA XÁC NHẬN bởi chủ dự án** (đổi lại được bằng một PR nếu chọn A).

## Hiện trạng trước thay đổi

`OperationJournal.IsGroupMemberCompleted` coi thành viên của nhóm Recycle là xong khi `!FileExists(member.Source)`. Sau sự cố giữa chừng, tệp có thể
đã bị xóa hẳn hoặc di chuyển đi chỗ khác chứ không vào thùng rác; Undo sau đó không khôi phục được mà journal vẫn ghi Committed.

## Các phương án

| | Thay đổi | Ưu | Nhược |
|---|---|---|---|
| A | Giữ nguyên | Không rủi ro; khớp bản Rust hiện tại | Nhóm bị ghi Committed dù có thành viên không ở trong thùng rác |
| B | Reconcile của nhóm Prepared hỏi `ContainsRecycledItem` cho từng thành viên không phải xóa vĩnh viễn; không hỏi khi sửa dòng đã Committed bởi bản cũ | Cùng chuẩn P-331 với Recycle đơn lẻ; không bao giờ báo "đã vào thùng rác" khi chưa chứng minh được | Mỗi thành viên một lần liệt kê thùng rác (chậm, nhưng chỉ chạy lúc khởi động với nhóm còn Prepared); thùng rác không hỏi được thì nhóm ở lại Prepared đến lần khởi động sau |
| C | B nhưng cũng hỏi khi sửa dòng đã Committed | Đồng nhất tuyệt đối | Người dùng dọn thùng rác sau đó sẽ làm nhóm bị đổi sang Failed: sai |

## Khuyến nghị

Phương án B. Mã `failureCode`: nhóm Recycle thất bại vì thành viên mất nhưng không có trong thùng rác dùng `PendingUnconfirmed`; còn thành viên vẫn tồn tại hoặc nhóm Undo giữ mã cũ `SourceStillExistsAfterRecovery`.

## Đã làm

`OperationJournal.cs`: tham số `askRecycleBin` của `IsGroupMemberCompleted` (chỉ `ReconcileOne` truyền true). Test mới `JournalGroupRecycleBinReconcileTests` (7 trường hợp, gồm thành viên Permanent,
không có thùng rác, thùng rác ném lỗi, sửa dòng bản cũ không hỏi thùng rác). Đột biến "không bao giờ hỏi" làm 4/7 test đỏ.

## Ảnh hưởng tới bản Rust

Bản Rust (`reconcile.rs` quanh dòng 497) giống C# cũ; cần đồng bộ mốc spec (SYNC-LEDGER.md, repo Rust) và chạy lại golden của reconcile nhóm.
