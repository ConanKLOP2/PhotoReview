---
id: SETTINGS-DECODER-BACKEND-LIST
order: 1721
summary: |-
  Settings > Hiệu năng chỉ còn hai backend giải mã thật: WIC Direct (mặc định, chỉ số 0) và TurboJPEG (chỉ số 1). Mục "WPF (mặc định, an toàn)" đã bỏ vì backend WPF bị gỡ và được WIC Direct phục vụ nên chọn nó không đổi gì. Giá trị lưu `DecoderBackend="Wpf"` vẫn đọc được, hiển thị là WIC Direct và KHÔNG bị ghi đè khi chỉ mở/đóng Settings (chỉ đổi khi người dùng thực sự chọn mục khác); "Đặt lại mặc định" chọn WIC Direct. Giữ nguyên thành viên enum `Wpf` và định dạng file cấu hình. Đã xoá khoá `enum.decoderBackend.wpf` (en/vi). Trạng thái: CHƯA XÁC NHẬN.
---

# SETTINGS-DECODER-BACKEND-LIST - bỏ mục backend WPF khỏi Settings (2026-12-09)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Sau khi gỡ app WPF, `DecoderBackend.Wpf` được `WicDirect` phục vụ. Combobox vẫn đưa mục "WPF (mặc định, an toàn)": chọn nó không đổi gì và nhãn "mặc định" sai.

## 2. Đã làm

- Combobox chỉ còn `WicDirect` (0) và `TurboJpeg` (1) (`PerformanceSettingsPage`, `SettingsFieldMap`).
- Đọc: `Wpf` và `WicDirect` đều hiện chỉ số 0.
- Ghi: chỉ số 1 -> `TurboJpeg`; chỉ số 0 -> giữ nguyên `Wpf` nếu đang lưu `Wpf` (mở/đóng Settings không ghi đè), ngược lại `WicDirect`.
- "Đặt lại mặc định" -> chỉ số 0, lưu `WicDirect`.
- Enum `DecoderBackend.Wpf` và file cấu hình không đổi. Xoá khoá `enum.decoderBackend.wpf` khỏi en/vi/notes/inventory.

## 3. Kiểm chứng

Test ở mức presenter (`SettingsPresenterTests`) và model trang (`SettingsPerformancePageTests`), không mở cửa sổ.

## 4. Cách hoàn tác

Revert commit này: mục WPF trở lại combobox (chỉ số 0/1/2) cùng khoá localization.
