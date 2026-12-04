---
id: FITWIDTH-SCROLLBAR-PREDICT
order: 1610
summary: |-
  CHƯA XÁC NHẬN: Fit width của shell Win32 quyết định trước có thanh cuộn dọc hay không từ kích thước client đầy đủ và tỉ lệ ảnh (không theo layout trước đó); ở vùng sát ngưỡng chọn bề rộng lớn nhất không cần thanh (cao đúng bằng client); một checkpoint golden ghi đúng lỗi cũ được ngoại lệ có tên trong hai bộ replay, file golden giữ nguyên. Chế độ xem đầu của shell Win32 nay đi qua `PointerInputController.ApplyInitialViewAsync` (neo cuộn và hiệu chỉnh khi đổi ảnh, như bản WPF).
---

# FITWIDTH-SCROLLBAR-PREDICT — Fit width không còn phụ thuộc layout trước đó

**Trạng thái: CHƯA XÁC NHẬN** (làm theo phương án khuyến nghị, chờ chủ dự án xác nhận).

## Lỗi

Fit width tính từ viewport của lượt layout trước, còn bước hiệu chỉnh (`CorrectForSideScrollbarAsync`) chỉ xử lý trường hợp
tràn, không xử lý trường hợp hụt. Cửa sổ 1000 DIP, thanh cuộn 10 DIP:

- Từ ảnh cao (đang có thanh dọc) sang ảnh ngang 3000x1000: ảnh dừng ở 990, không có thanh cuộn; bấm W lần nữa mới được 1000.
- Ảnh sát ngưỡng 3000x1805 trong cửa sổ 1000x600: luôn dừng ở 990 mà không có thanh cuộn.

## Quy tắc mới (`FitWidthRule`, App.Shared/Viewport)

W x H là client đầy đủ, t là chỗ thanh cuộn chiếm, a = rộng/cao của ảnh:

| Điều kiện | Bề rộng ảnh | Thanh dọc |
|---|---|---|
| W/a <= H | W | không |
| (W-t)/a > H | W-t | có |
| còn lại (sát ngưỡng) | H x a | không |

- **Quy ước sát ngưỡng:** rộng 1000 thì tràn (cần thanh), rộng 990 thì lại không cần thanh, nên cả hai đều không nhất quán.
  Chọn ảnh rộng nhất không cần thanh: cao đúng bằng client, hai bên hở tổng cộng dưới t DIP. Kết quả chỉ phụ thuộc client và
  tỉ lệ ảnh nên không thể dao động 1000/990. (Có nhân 1 - 1e-12 để sai số dấu phẩy động không làm thanh hiện lại.)
- **Thanh ngang:** bề rộng dự đoán không vượt W nên không sinh thanh ngang. Chỉ zoom bị kẹp ở `MinZoom` mới tràn ngang, khi
  đó zoom không phụ thuộc dự đoán và bước hiệu chỉnh cũ vẫn chạy.
- **DPI:** mọi kích thước là DIP, a là tỉ lệ pixel; zoom = bề rộng x DPI / pixel nguồn.
- **Chính sách thanh cuộn Overlay/Hidden:** t = 0.
- **Hai lượt (T89 không đổi):** khi dự đoán không có thanh, bề rộng được áp ngay ở lượt đầu. Khi có thanh, lượt đầu vẫn lấp
  viewport của layout hiện tại như cũ (giữ nguyên cách neo cuộn mà golden ghi), lượt hiệu chỉnh đưa về bề rộng dự đoán, kể cả
  khi hụt. Hiệu chỉnh bỏ qua nếu viewer đã rời Fit width (sang ảnh khác). `FitViewController` (vòng hội tụ Fit) không sửa.
- **Đổi kích thước nguồn (RAW) khi đang Fit width:** quyết định lại theo quy tắc trên với client hiện tại, thay vì giữ nguyên
  bề rộng cũ.
- Hợp đồng đóng băng C-07 (`IImageSurface`) không đổi: `PointerInputController` nhận client + độ dày thanh qua tham số
  constructor (`ViewportController.FitWidthBox`).

## Ngoại lệ golden

`tests/Fixtures/golden/input-scripts.v1.json` giữ nguyên từng byte. Checkpoint thứ ba của kịch bản
`initial-view-FitWidth-on-next-images` ghi đúng lỗi này (1270 trong viewport 1280). `FitWidthGoldenDeviation`
(PhotoReview.TestSupport) thay riêng checkpoint đó bằng zoom 0,106667, extent 1280 x 106,667 cho cả hai bộ replay; mỗi bộ đòi
ngoại lệ được dùng đúng một lần, và nó ném lỗi nếu checkpoint không còn ghi lỗi cũ.

## Chưa làm

- Fit height có cấu trúc đối xứng (có thể hụt theo chiều cao sau layout có thanh ngang); chưa sửa.

## Nối chế độ xem đầu vào shell Win32

**Lỗi đã xác nhận:** trong shell Win32, `ShellInput.ApplyInitialViewAsync` chỉ có test gọi (WP-22 để lại cho WP-21 nối).
Khi chạy thật, mỗi lần đổi ảnh đi qua `MainViewModelCompositionRoot.ApplyInitialView`: chỉ đổi zoom, không neo cuộn
(`FitWidthAnchor`, tâm cho Fit height), không hiệu chỉnh thanh cuộn. Bản WPF (`git show 42f78121`) ghi đè
`WpfPresentationSink.ApplyInitialViewModeOverride` bằng `_pointer.ApplyInitialViewAsync(...).FireAndLog(...)`.

**Cách làm:** `Win32PresentationSink.ApplyInitialViewModeOverride`, được `ShellMainWindow.RegisterInput` gán và gỡ khi đóng
cửa sổ. Giữ thứ tự của WPF: lượt đầu (zoom và neo cuộn) chạy đồng bộ ngay trong lời gọi của presenter; presenter không chờ
lượt hiệu chỉnh; một thao tác viewport mới hơn (đổi ảnh, zoom) làm lượt cũ bị bỏ qua `ViewportOperationVersion`. Presenter
chỉ gọi sink khi navigation còn hiện hành. Không thêm lần đọc đĩa nào, chỉ tính layout trong bộ nhớ.

**Một điểm khác WPF (CHƯA XÁC NHẬN):** khi host cung cấp `FitWidthBox` (shell), lượt đầu của mọi chế độ nhận client đầy đủ
như đường mặc định trước đây, không lấy viewport của layout cũ. Nếu nối y nguyên như WPF thì Fit height của ảnh đứng sau ảnh
có thanh ngang sẽ hụt 10 DIP (không tràn nên không được hiệu chỉnh). Phím H (`FitHeightAsync`) không đổi.

**Giữ nguyên:** các chế độ 100 %, 200 %, mức click zoom không đụng vị trí cuộn; giữ zoom giữa các ảnh không đổi gì; Fit vẫn
lấp đầy client. Khi cả hai thanh xuất hiện ở lượt đầu, điểm neo lệch tối đa nửa thanh cuộn (5 DIP) so với tâm viewport cuối
cùng, giống hành vi sẵn có của controller dùng chung.

## Cách hoàn tác

`git revert` các commit mang mã `FITWIDTH-SCROLLBAR-PREDICT` (gồm việc nối chế độ xem đầu, `FitWidthRule`, tham số `fitWidthBox`, `FitWidthGoldenDeviation`
và các test), rồi chạy lại `tools/generate-open-decisions.ps1`. Không có cài đặt hay dữ liệu người dùng nào thay đổi.

## Test

`FitWidthScrollbarTests` (Shell.Tests): ảnh ngang sau ảnh cao, sát ngưỡng (từ Fit và sau ảnh cao, bấm lại không dao động), ảnh
cao sau layout của cửa sổ nhỏ hơn, DPI 1,25/1,5/2, đổi kích thước nguồn, giữ zoom, đổi ảnh trong lúc chờ lượt render.

`ShellInitialViewTests` (Shell.Integration.Tests, qua `ShellStartup` thật): Fit width lúc khởi động và khi đổi ảnh, điều
hướng dồn dập, zoom mới hơn trước lượt render, Fit height (kể cả sau ảnh có thanh ngang), Fit sau ảnh đang zoom, 100 %/200 %/
click zoom, giữ zoom.
