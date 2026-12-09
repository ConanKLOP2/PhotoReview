---
id: FITHEIGHT-SCROLLBAR-PREDICT
order: 1731
summary: |-
  CHƯA XÁC NHẬN: Fit height (phím H và chế độ xem đầu) của shell Win32 quyết định trước có thanh cuộn ngang hay không từ kích thước client đầy đủ và tỉ lệ ảnh, đối xứng với FITWIDTH-SCROLLBAR-PREDICT; ở vùng sát ngưỡng chọn ảnh cao nhất không cần thanh (rộng đúng bằng client). Không có golden nào ghi lỗi này.
---

# FITHEIGHT-SCROLLBAR-PREDICT — Fit height không còn hụt một độ dày thanh cuộn

**Trạng thái: CHƯA XÁC NHẬN** (làm theo phương án khuyến nghị, chờ chủ dự án xác nhận).

## Lỗi (đã tái hiện bằng test trước khi sửa)

Client 1000 x 600 DIP, thanh cuộn 10 DIP. Ảnh sát ngưỡng 3000x1790: cao 600 thì rộng 1005,6 (tràn, cần thanh ngang), cao 590
thì rộng 988,8 (không cần thanh). Sau ảnh ngang 3000x1000 (đang có thanh ngang, viewport cao 590) Fit height giữ 590 và
không có thanh cuộn, tức hụt 10 DIP; cũng xảy ra khi bấm H nhiều lần. Đây là trường hợp đối xứng của FITWIDTH-SCROLLBAR-PREDICT.

## Quy tắc mới (`FitHeightRule`, App.Shared/Viewport)

W x H là client đầy đủ, t là chỗ thanh cuộn chiếm, a = rộng/cao của ảnh:

| Điều kiện | Chiều cao ảnh | Thanh ngang |
|---|---|---|
| H x a <= W | H | không |
| (H-t) x a > W | H-t | có |
| còn lại (sát ngưỡng) | W / a | không |

Cùng quy ước sát ngưỡng như Fit width: ảnh cao nhất không cần thanh (rộng đúng bằng client, dưới t DIP hở phía dưới), nhân
1 - 1e-12 để sai số dấu phẩy động không làm thanh hiện lại. Kết quả chỉ phụ thuộc client và tỉ lệ ảnh nên không dao động.
Thanh dọc không bao giờ sinh từ chiều cao dự đoán (không vượt H). Mọi kích thước là DIP nên DPI không đổi quy tắc.

## Cách nối

- Phím H (`FitHeightAsync`) và chế độ xem đầu Fit height dùng `ApplyFitHeight`: dự đoán không có thanh thì áp ngay; có thanh
  thì lượt đầu vẫn lấp viewport hiện tại (giữ neo cuộn như golden ghi, bảo vệ T89 hai lượt), lượt hiệu chỉnh đưa về chiều
  cao dự đoán (`ApplyPlannedFitHeight`). Chỉ áp dụng khi host cung cấp `FitWidthBox` (shell); không đổi `FitViewController`.
- `ViewerState.SwapSourceSize` đang ở Fit height quyết định lại theo quy tắc (RAW đổi kích thước nguồn).
- Không cần kiểm tra "hụt" riêng như Fit width: lượt đầu đã áp ngay chiều cao dự đoán khi không có thanh.

## Golden

Không golden nào ghi lỗi này: `InputGoldenShellTests`, `ViewportInputGoldenTests` xanh, không cần ngoại lệ có tên; `tests/Fixtures/golden/*` và
`contracts.v1.txt` không đổi.

## Cách hoàn tác

`git revert` commit mang mã `FITHEIGHT-SCROLLBAR-PREDICT` (`FitHeightRule`, thay đổi trong `PointerInputController`,
`ViewerState` và test), rồi chạy lại `tools/generate-open-decisions.ps1`. Không có cài đặt hay dữ liệu người dùng nào thay đổi.

## Test

`FitHeightScrollbarTests` (Shell.Tests): sát ngưỡng sau ảnh ngang có thanh (H và chế độ xem đầu, DPI 1/1,5/2), từ Fit bấm lại
không dao động, ảnh rõ ràng rộng hơn, ảnh hẹp hơn sau ảnh có thanh (đúng 1 lần đổi zoom), đổi kích thước nguồn sát ngưỡng.
