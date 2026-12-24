---
id: OPT-BUILD-SPAWN
order: 1841
summary: |-
  Giảm tiến trình sinh ra mỗi lần build (CHƯA XÁC NHẬN): (1) EnsureLibRawBinary chỉ gọi powershell.exe khi DLL/gói nguồn lệch pin, còn lại băm bằng GetFileHash trong tiến trình MSBuild (build no-op của project LibRaw 1130 ms -> 660 ms, không còn PowerShell); (2) Directory.Build.targets gọi git 1 lần/project (show-ref các ref) rồi đọc số patch/ahead từ obj/photoreview-version.cache khoá theo các ref (53 -> 14 lần git cho build Shell, version PhotoReview.dll không đổi). Test tích hợp đỏ trước, xanh sau.
---

# OPT-BUILD-SPAWN - bớt tiến trình PowerShell và git trong mỗi build (2026-12-24)

## 1. Vấn đề (đã đo)

- `EnsureLibRawBinary` chạy `powershell.exe -File tools/fetch-libraw.ps1` ở MỌI build của project LibRaw (cả hai cấu hình AnyCPU/x64), chỉ để băm
  libraw.dll (1,1 MB) và gói nguồn (3,5 MB) rồi in PASS. Đo `dotnet msbuild -t:EnsureLibRawBinary`: 1130 ms (3 lần: 1139/1138/1134).
- `PhotoReviewComputeVersion` (Directory.Build.targets) gọi 4 lệnh git cho từng project (+1 `git status` cho shell). Build `PhotoReview.Shell.Win32` Release:
  53 lần spawn git (đếm bằng git.cmd bọc ghi log), kết quả giống hệt giữa các project.

## 2. Sửa

- LibRaw: target đọc hai tệp pin, băm DLL và gói bằng task `GetFileHash` có sẵn của MSBuild, và chỉ `Exec` script khi thiếu tệp, lệch pin hoặc DLL không tồn tại
  (vẫn fail-closed; tuỳ chọn `LibRawFetchOnEveryBuild=false` giữ nguyên nghĩa). Sau sửa: 655/722/657 ms, không có dòng PASS (script không chạy).
  Đột biến: đổi 1 byte libraw.dll -> build tự cài lại và hash khớp lại.
- Phiên bản: một `git show-ref --head --hash` (HEAD, origin/master, master, tag; không in lỗi khi thiếu ref, đầu ra có dấu nháy bị loại) mỗi project; nếu dòng cache `obj/photoreview-version.cache` có đúng bốn ref đó thì lấy patch/ahead từ cache,
  nếu không thì chạy như cũ (merge-base, rev-list x2) và ghi cache. Sau sửa: 14 lần git cho cùng build (13 project + 1 `git status` của shell); lần khởi đầu song song có thể tính trùng nhưng kết quả như nhau.
  `InformationalVersion` 2.0.550+80018a02.dirty và `FileVersion` 2.0.550.0 của PhotoReview.dll không đổi so với trước sửa.

## 3. Test

`LibRawBuildTargetTests` (thêm 2: pin khớp -> không chạy script; pin lệch -> chạy) và `GitVersionCacheTests` (mới, git.cmd giả: lạnh 4 lần git, ấm 1 lần, cùng version;
đổi ref -> tính lại). Hai ca chính (pin khớp -> không spawn; cache ấm -> 1 lần git) đỏ trên mã cũ, xanh sau sửa; hai ca còn lại bảo vệ hướng ngược (pin lệch, ref đổi) và xanh cả hai phía.

## 4. Chưa xác nhận / hoàn tác

- CHƯA XÁC NHẬN: chủ sở hữu đồng ý bỏ spawn; CI chưa chạy (cần fetch-depth: 0 như cũ, không đổi).
- Rủi ro đã biết: nếu tệp cache hỏng/cụt thì chỉ là cache miss (regex đòi dòng kết thúc `END`). Xoá `obj/photoreview-version.cache` để ép tính lại.
- Hoàn tác: `git revert` commit này (trả Exec vô điều kiện và 4 lệnh git/project).