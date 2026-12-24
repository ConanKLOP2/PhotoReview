---
id: OPT-RUNTIME-KNOBS-REJECTED
order: 1842
summary: |-
  Thử nghiệm núm runtime (CHƯA XÁC NHẬN, không đổi mã): GC.AddMemoryPressure KHÔNG kích gen2 trong vòng churn 4 luồng x 160 buffer 24 MB (0 lần gen2, giữ nguyên); UseNls tiết kiệm 2,4 MB working set và ~20 ms CPU nhưng đổi định dạng ngày vi ("13:05" -> "1:05 CH", tên tháng) nên bị loại; TieredPGO=0 chưa đo lại vì máy này không còn fixture ảnh (C:\Xiuren\[[DONE] rỗng), giữ quyết định TUNE-DEVICE-DEFAULTS (b).
---

# OPT-RUNTIME-KNOBS-REJECTED - F3/F4/F6 đã kiểm, không đổi (2026-12-24)

| Ý tưởng | Kết quả đo | Quyết định |
|---|---|---|
| Bỏ `GC.AddMemoryPressure` trong `NativePixelMemory` | Test đếm: 4 luồng, cửa sổ 16 buffer 4096x1536 (24 MB) sống/luồng, 160 lần cấp phát/luồng; `GC.CollectionCount(2)` tăng 0 với AddMemoryPressure còn nguyên (cả ở cửa sổ 4) | Không đo được lợi ích; giữ nguyên (lưới an toàn cho buffer quên Dispose) |
| `System.Globalization.UseNls=true` thay ICU | Console JIT: icu*.dll 1 -> 0, working set 26,7 -> 24,3 MB, CPU ~145 -> ~120 ms. Số (N0/F0/0.##) giống hệt; ngày `vi` KHÁC: "g" 24/12/2026 13:05 -> "1:05 CH", "D"/"F" đổi chữ ("Thứ Năm, 24 tháng 12" -> "24 Tháng Mười Hai") | Loại: đổi hiển thị người dùng; chỉ xét lại nếu mọi ngày được định dạng bằng mẫu tường minh |
| `TieredPGO=false` cho bản JIT/R2R | Chưa đo: fixture F4 (`C:\Xiuren\[[DONE]`) rỗng trên máy này, ảnh tổng hợp không đại diện | Giữ quyết định cũ (TUNE-DEVICE-DEFAULTS b); cần chạy lại trên fixture thật với chỉ số CPU (Process.TotalProcessorTime) nếu chủ sở hữu muốn |

CHƯA XÁC NHẬN: cả ba. Hoàn tác: không có thay đổi mã để hoàn tác.