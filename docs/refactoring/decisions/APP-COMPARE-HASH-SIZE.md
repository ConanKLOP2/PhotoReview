---
id: APP-COMPARE-HASH-SIZE
order: 1813
summary: |-
  `CompareViewModel.LoadAsync` bỏ hash (đọc đầy đủ + SHA256 hai file) khi hai file có độ dài khác nhau, kết quả hiển thị là khác nhau, giống nhánh RAW/không-RAW có sẵn. Độ dài vẫn lấy dù tuỳ chọn hiển thị kích thước tắt (chỉ khi hash bật). Test `CompareViewModelHashSizeSkipTests`: khác độ dài = 0 lần gọi hash (trước 2), cùng độ dài vẫn hash 2 lần. Test cũ `CompareViewModelTests` dùng hai độ dài khác nhau chỉ để hiển thị nên đổi sang cùng độ dài. Trạng thái: CHƯA XÁC NHẬN.
---

# APP-COMPARE-HASH-SIZE (2026-12-24)

Trạng thái: **CHƯA XÁC NHẬN** (làm theo khuyến nghị, chờ chủ dự án duyệt).

## 1. Vấn đề

Hai file khác độ dài không thể giống byte nhau nhưng vẫn bị đọc và SHA256 toàn bộ (10-60 MB) mỗi cặp compare mới.

## 2. Đã làm

`CompareViewModel.LoadAsync` bỏ hash (đọc đầy đủ + SHA256 hai file) khi hai file có độ dài khác nhau, kết quả hiển thị là khác nhau, giống nhánh RAW/không-RAW có sẵn. Độ dài vẫn lấy dù tuỳ chọn hiển thị kích thước tắt (chỉ khi hash bật). Test `CompareViewModelHashSizeSkipTests`: khác độ dài = 0 lần gọi hash (trước 2), cùng độ dài vẫn hash 2 lần. Test cũ `CompareViewModelTests` dùng hai độ dài khác nhau chỉ để hiển thị nên đổi sang cùng độ dài.

Bước 3 của `LoadAsync` dùng độ dài đã có (hoặc stat ngoài UI thread khi chỉ hash bật); chỉ bỏ hash khi cả hai độ dài đều biết và khác nhau.

## 3. Cách hoàn tác

Bỏ điều kiện so độ dài trong `CompareViewModel`. Hoặc revert commit này.
