---
id: COMPARE-KEYBOARD-SELECT
order: 1711
summary: |-
  Chưa xác nhận: ở chế độ so sánh, Tab / Shift+Tab chuyển tiêu điểm bàn phím giữa hai ô (vòng tròn), Enter / Space chọn ô đang có tiêu điểm, như app WPF cũ. Enter / Space chỉ bị chiếm khi một ô đang có tiêu điểm; Tab bị dành riêng nên không trùng phím tắt người dùng.
---

# COMPARE-KEYBOARD-SELECT - chọn ô so sánh bằng bàn phím

## Hiện trạng

App WPF cũ cho hai ô compare là điểm dừng Tab: Tab / Shift+Tab chuyển giữa các ô, Enter / Space chọn ô. Shell Win32 chỉ chọn bằng click (`TrySelectCompareAt`).

## Quyết định (CHƯA XÁC NHẬN, đã làm theo khuyến nghị)

- Bộ điều khiển thuần `CompareKeyboardNavigator` giữ ô có tiêu điểm. Tab: không tiêu điểm thì vào ô trái, Shift+Tab vào ô phải, rồi đi vòng tròn.
- Enter / Space chọn ô có tiêu điểm (`CompareViewModel.SelectLeft/SelectRight`). Khi chưa có ô nào có tiêu điểm, hai phím này vẫn là phím tắt người dùng (Skip, Move...).
- Compare tắt hoặc không ô nào có ảnh: không xử lý phím, xoá tiêu điểm. Chỉ một ô có ảnh: Tab giữ tiêu điểm ở ô đó.
- Phím Tab đã bị dành riêng trong cấu hình phím tắt, nên không phá phím tắt người dùng; phím tắt có Alt không bị ảnh hưởng.
- Ô có tiêu điểm nhưng chưa chọn được vẽ viền xám sáng (#D0D0D0), ô đã chọn vẫn viền xanh lá.

## Cách hoàn nguyên

Revert commit của mục này (xoá `CompareKeyboardNavigator`, các điểm nối trong `ShellInput` và `CompareLayer`); hành vi trở về chỉ chọn bằng click.
