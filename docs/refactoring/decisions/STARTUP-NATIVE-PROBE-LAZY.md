---
id: STARTUP-NATIVE-PROBE-LAZY
order: 1801
summary: |-
  Khởi động không còn nạp/thăm dò turbojpeg.dll và libraw.dll trên đường tới ảnh đầu khi dùng mặc định (WIC Direct + JPEG): backend TurboJPEG/LibRaw được thăm dò một lần khi lần đầu bị hỏi (IsRegistered/Create), bộ giải mã RAW (RawDecoder + LibRawPreviewFallback + LibRawDecoder) chỉ dựng ở lần giải mã RAW đầu tiên, và bộ giải mã full-decode RAW của PreviewImageService chỉ thăm dò khi người dùng zoom một RAW với RawFullDecode=OnZoom. Không đổi hành vi quan sát được: danh sách backend ở Settings vẫn đúng, thông báo "không khả dụng" vẫn ghi đúng một lần (nay ở lúc backend được hỏi). Trạng thái: CHƯA XÁC NHẬN.
---

# STARTUP-NATIVE-PROBE-LAZY - hoãn thăm dò decoder native (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

`DecoderBackend` mặc định là `WicDirect`, nhưng dựng `PreviewImageService` (trên đường tới decode sớm của ảnh đầu) vẫn chạy
`TurboJpegAvailability.Probe` (nạp turbojpeg.dll 3 MB + tjInitDecompress) và `LibRawAvailability.Probe` (nạp libraw.dll, ~100 lần dò export,
libraw_init/close, rồi gỡ DLL nên lần dùng thật phải nạp lại), cộng dựng RawDecoder/LibRawPreviewFallback/LibRawDecoder và bộ full-decode RAW.
Chi phí đó (LoadLibrary + init, ~4 MB ảnh DLL) nằm trên đường quan trọng của ảnh JPEG đầu tiên dù không dùng.

## 2. Đã làm

- `DecoderProviders.CreateDeferred`: liệt kê mọi provider, kèm hàm "khả dụng" có nhớ (Lazy) cho TurboJpeg và LibRaw; `ImageDecoderFactory` nhận thêm
  `availability`, `IsRegistered` và `Create` hỏi nó lúc cần. `DecoderProviders.Create` (dạng eager) giữ nguyên hành vi, dựng trên `CreateDeferred`.
- `ServiceFactories.CreateRawDecoder` (bản công khai) trả `LazyImageDecoder`: RawDecoder dựng ở lần Decode/ReadInfo đầu.
- `PreviewImageService` nhận `rawFullDecoderFactory` (Lazy): chỉ gọi khi zoom RAW và cài đặt bật.

## 3. Kiểm chứng

Test mức model (`DeferredNativeBackendTests`, `PreviewImageServiceMutationTests`): đếm số lần probe = 0 khi dựng factory và khi tạo WicDirect/Wpf; = 1 (và 1 dòng log)
sau khi hỏi TurboJpeg; factory RAW full-decode = 0 lần cho tới khi yêu cầu RAW zoom. Mutation (bỏ kiểm tra availability; gọi factory trong constructor) làm test đỏ.
Chưa đo thời gian thực: lợi ích là bỏ LoadLibrary + probe khỏi đường ảnh đầu (đo cold bằng PHOTOREVIEW_PERF_TRACE khi có dịp).

## 4. Cách hoàn tác

Revert commit: `SharedServiceRegistration` quay lại `DecoderProviders.Create` + `LibRawAvailability.Probe` ngay lúc dựng.
