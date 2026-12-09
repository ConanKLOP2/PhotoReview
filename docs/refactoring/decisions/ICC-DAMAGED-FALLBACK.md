---
id: ICC-DAMAGED-FALLBACK
order: 1701
summary: |-
  Chưa xác nhận: ảnh JPEG có hồ sơ màu ICC nhúng bị hỏng nay vẫn hiển thị. WicDirectDecoder thử lại đúng một lần, bỏ qua hồ sơ màu (coi như sRGB), chỉ khi bước chuyển màu ICC thất bại; lỗi giải mã khác không bị che.
---

# ICC-DAMAGED-FALLBACK - ảnh có hồ sơ ICC hỏng vẫn hiển thị

## Hiện trạng

Sau khi gỡ WPF, decoder WPF cũ (từng thử lại không dùng hồ sơ màu) không còn. `WicDirectDecoder` ném `NotSupportedException`
khi hồ sơ ICC nhúng hỏng, nên ảnh không hiển thị.

## Quyết định (CHƯA XÁC NHẬN - đã làm theo đề xuất)

| | Phương án | Ưu | Nhược |
|---|---|---|---|
| A | Giữ nguyên, ảnh báo lỗi | Không đổi code | Ảnh tốt nhưng hồ sơ hỏng không xem được |
| B (đã chọn) | Thử lại một lần, bỏ hồ sơ màu (coi như sRGB), chỉ khi lỗi do chuyển màu ICC | Ảnh hiển thị; đường nhanh không đổi (không đọc thêm, không cấp phát thêm khi hồ sơ tốt) | Màu có thể lệch nhẹ nếu ảnh thực ra là AdobeRGB; lỗi hiếm nên đọc lại tệp một lần |

## Cách hoàn tác

Bỏ khối `catch (NotSupportedException ex) when (IsIccProfileFailure(ex))` và lần giải mã lại trong `WicDirectDecoder.Decode`,
đánh dấu `Skip` lại cho `DamagedIccProfileTests.DamagedProfile_StillDecodes`.
