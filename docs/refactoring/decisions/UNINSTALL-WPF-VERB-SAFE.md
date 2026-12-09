---
id: UNINSTALL-WPF-VERB-SAFE
order: 1722
summary: |-
  `deploy/uninstall-photo-review-association.ps1 -Variant Wpf` chỉ xoá khoá menu thư mục Explorer "PhotoReview" (Directory\shell và Directory\Background\shell) khi lệnh của nó trỏ tới PhotoReview.App.exe (app WPF cũ); verb có lệnh trỏ tới PhotoReview.exe (tích hợp Explorer của shell mới dùng chung tên khoá) hoặc không có lệnh thì được giữ, quyết định riêng từng khoá. Biến thể Shell không đổi. Script vẫn chỉ ASCII; test dùng khoá HKCU riêng (`-ClassesPath`). Trạng thái: CHƯA XÁC NHẬN.
---

# UNINSTALL-WPF-VERB-SAFE - gỡ verb WPF không đụng verb của shell (2026-12-09)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Khoá verb "PhotoReview" cũng do tích hợp Explorer của shell Win32 ghi; `-Variant Wpf` xoá nó vô điều kiện nên có thể phá menu đang dùng.

## 2. Đã làm

Với `-Variant Wpf`, mỗi khoá verb chỉ bị xoá khi giá trị mặc định của `command` khớp `PhotoReview.App.exe` (không phân biệt hoa thường); các trường hợp khác in "Kept ..." và giữ lại. Thêm hai test trong `ShellAssociationScriptTests` (khoá HKCU riêng).

## 3. Cách hoàn tác

Revert commit này; script quay về xoá vô điều kiện khoá "PhotoReview".
