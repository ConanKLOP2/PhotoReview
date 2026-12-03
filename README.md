# PhotoReview

[English](#english) | [Tiếng Việt](#tiếng-việt)

---

<a name="english"></a>
## English

PhotoReview is a Windows application for browsing, comparing, and organizing photos in Explorer order. The release package is one executable: the Win32 + Direct2D shell `PhotoReview.exe` (the legacy WPF app is no longer shipped, see [The executable](#the-executable-win32-shell)). The application prioritizes fast image rendering, recoverable file operations, and entirely local data processing.

### Key Features

- Reads file order from Windows Explorer when a valid native snapshot is available; falls back to an internal sorting order during wait times or when Shell is unavailable. Sort modes `Default` (folder order as returned by the file system) and `Name A→Z / Z→A` (app order) skip the Explorer query.
- Features Fast, Preview, and Original modes; bounded RAM/disk image caching; memory pressure checks for preloading.
- Opens CR2, CR3, NEF, ARW, DNG, RAF, ORF and RW2 using embedded JPEG previews by default; optional LibRaw sensor decode on zoom and configurable JPG+RAW grouping (ADR 0009).
- Delete operations move files to the Recycle Bin; Move/Copy/Delete actions are journaled to support Undo and recovery.
- Supports side-by-side Compare, optional hash/dimension verification, batch duplicate cleanup with a confirmation step, zoom in source pixels (wheel, click-to-zoom, arrow-key pan, right-click Zoom menu), Fit and fullscreen views, and keyboard shortcuts.
- Images and file paths are processed locally; internal diagnostics are only enabled when configured.
- Optional manual update check (Settings > General > Updates): only when you click the button, the app asks GitHub for the latest release number and offers a link to the download page. This is the only feature that uses the network; nothing about your photos or paths is sent, and nothing is downloaded or installed automatically.

See [Architecture](docs/architecture.md) and [Image Loading Mechanisms, Safety Invariants, and Benchmark Guide](docs/APP-MECHANISMS-VI.md) before modifying the pipeline or interpreting performance metrics.

### Requirements

- Windows 10/11 x64.
- .NET 10 Windows Desktop Runtime for the framework-dependent build; self-contained builds include the runtime.
- To build: .NET SDK 10.0.404 or a later feature band (`global.json`, `rollForward: latestFeature`). The build fetches the hash-pinned native DLLs itself (`tools/fetch-native.ps1`, `tools/fetch-libraw.ps1`; see [native/README.md](native/README.md)). Release builds treat warnings as errors.
- Only for the optional Native AOT build of `PhotoReview.exe`: Visual Studio "Desktop development with C++" (MSVC x64 build tools) and a Windows SDK.
- The scripts under `tools/` run in Windows PowerShell 5.1 (`powershell.exe`); PowerShell 7 (`pwsh`) is not required.

### Build, Test, and Publish

```powershell
dotnet build PhotoReview.slnx -c Release
.\tools\verify-all.ps1
.\tools\publish-release.ps1
.\tools\verify-release.ps1 -ReleaseDirectory 'src/PhotoReview.App/bin/Release/net10.0-windows/publish'
```

`tools/publish-release.ps1` publishes the shell (`PhotoReview.exe`) alone into one folder (add `-IncludeWpf` to also publish the legacy WPF `PhotoReview.App.exe` from source; verify it with `verify-release.ps1 -IncludeWpf`); add `-Aot` (skipped with a warning when MSVC is missing) or `-RequireAot` (fails then) to also build the optional Native AOT variant of `PhotoReview.exe` into the sibling folder `publish-aot`. `src/PhotoReview.App/bin/Release/net10.0-windows/publish` (framework-dependent) is the supported local release folder; CI builds it (artifact `release-publish`) and the AOT variant (artifact `release-publish-aot`), and the Release workflow zips AOT with the framework-dependent folder under `fallback/`. Tests: `tools/verify-all.ps1` runs all eight xUnit projects (add `-Parallel`, `-Hidden`); a single project on a hidden desktop: `.\tools\run-tests-hidden.ps1 tests/PhotoReview.Shell.Tests --filter "Category!=Manual&Category!=Native&Category!=Slow" --blame-hang --blame-hang-timeout 120s` (details: [docs/TESTING.md](docs/TESTING.md)). CI runs the tests as six parallel jobs (`test-core`, `test-app`, `test-shell`, `test-shell-settings`, `test-integration`, `test-integration-slow`; the test builds skip the analyzers) beside `compile-gate` (whole solution, analyzers on) and `build-publish`; the aggregate job `build-test-publish` requires them all ([CI-OPTIMIZE-ROUND2](docs/refactoring/decisions/CI-OPTIMIZE-ROUND2.md)). Verification for self-contained builds uses separate scripts and paths in `tools/`; a successful build/test pass does not replace runtime benchmarks or GUI acceptance testing.

**Releasing:** CI tags every merge to `master` (`v2.0.N`) but does not create a release. A maintainer runs the **Release** workflow by hand (Actions → Release → Run workflow), enters an existing tag and chooses whether to create it as a **draft** (input `draft`, default off). It requires the CI check to have succeeded on the tagged commit, then attaches the framework-dependent zip with the zip and exe SHA256 and generated notes. A draft is invisible to the public until you press **Publish** under Releases.

**Downgrade note (camera RAW release):** this release writes JPEG+RAW capture actions to the operation journal as one line that lists every file of the capture. An older build only understands the first file of such a line. Before going back to an older build, open **Recovery** and resolve any unfinished Move/Copy/Delete of a JPEG+RAW capture first; a new build repairs lines an older build rewrote the next time it starts (see `docs/adr/0003-journal-startup.md`, "Older builds"), but it cannot recover a journal the older build already compacted.

**Upgrade note (camera RAW release):** camera RAW support is ON by default (`RawSupportEnabled`, RAW-70), so a `config.json` written by an older build, which has no such field, starts listing RAW files (CR2, CR3, NEF, ARW, DNG, RAF, ORF, RW2) in opened folders after the upgrade. JPEG+RAW pairing stays off by default (`RawPairMode` = Separate, so a JPEG and its RAW are two separate entries); you can change it under **Settings > JPEG+RAW pairs**. To go back, turn off **Settings > Enable Camera RAW support**. The app shows no in-app notice for this: there is no persisted "seen once" mechanism for informational notices (the startup dialog for `LastLoadRepairs` is for repaired invalid values; the repaired settings are written back once, so it does not repeat).

Note: `Microsoft.CodeAnalysis.CSharp` (Localization generator, `Directory.Packages.props`) must not be newer than the compiler in the installed .NET SDK; upgrade it only together with the SDK.

### Benchmarks

```powershell
dotnet run --project tools/PhotoReview.Benchmark.Cli/PhotoReview.Benchmark.Cli.csproj -c Release -- --benchmark-list-profiles
dotnet run --project tools/PhotoReview.Benchmark.Cli/PhotoReview.Benchmark.Cli.csproj -c Release -- --benchmark-all 'C:\path\to\image-folder' 'C:\path\to\output-folder'
```

Keep the machine, fixtures, viewport, mode, and cache state consistent when comparing runs.

### Performance and Display Settings

- `DecoderBackend`: Defaults to `WicDirect` (fastest, see ADR 0001); can be set to `Wpf` or `TurboJpeg`. Non-WPF backends automatically fall back to WPF when encountering supported codec errors.
- `ScalingQuality`: Defaults to `HighQuality` for visual fidelity; `Linear` reduces rendering overhead during zoom and pan operations.
- `UseSourceBytesCache`: Defaults to `false`. When enabled, the application keeps source file bytes in RAM with a 16 GiB quota to eliminate repeated disk reads; enable only after measuring real workloads.

### File Associations (Optional)

Register "Open with" for the seven raster extensions (`.jpg`, `.jpeg`, `.png`, `.bmp`, `.gif`, `.tif`, `.tiff`); the uninstall script removes exactly these seven. Camera RAW extensions are not registered: with Camera RAW support enabled in Settings, open RAW files by dragging them onto the window or by opening their folder. WebP/HEIC/HEIF (`.webp`, `.heic`, `.heif`, Settings > WebP and HEIC/HEIF, on by default) are not registered either; they decode through the Windows codecs only (HEIC needs "HEIF Image Extensions" + "HEVC Video Extensions" from the Microsoft Store, see Q-FMT-WEBP-HEIC).

```powershell
.\deploy\install-photo-review-association.ps1 -ExePath 'C:\path\to\PhotoReview.exe'   # asks you to type YES (-Force in a non-interactive host)
```

The default is `-Variant Shell` (ProgId `PhotoReview.Shell`). A WPF build made from source registers with `-Variant Wpf -ExePath '...\PhotoReview.App.exe'`. If your `.jpg` association still points to an old `PhotoReview.App.exe` that you deleted, register `PhotoReview.exe` again (and optionally `.\deploy\uninstall-photo-review-association.ps1 -Variant Wpf` to clear the stale entry).

Unregister:

```powershell
.\deploy\uninstall-photo-review-association.ps1
```

The same script also adds **Browse with PhotoReview** to Explorer's right-click menu of folders (and of the empty space inside a folder); pass `-NoFolderMenu` to skip it. It is per user (HKCU, no administrator rights). The app can also add or remove it itself: Settings → General → Explorer integration (it also repairs the path after the app is moved).

### The executable (Win32 shell)

The release zip holds ONE product: `PhotoReview.exe` built with Native AOT (no .NET installation needed), plus the same app under `fallback/` built framework-dependent, ReadyToRun (needs the .NET 10 Runtime, Microsoft.NETCore.App 10.x; the Windows Desktop Runtime is not required). The WPF app (`PhotoReview.App.exe`, `Imaging.Wpf`, `App.WpfWindows`) is no longer in the package; it still builds from source (`publish-release.ps1 -IncludeWpf`), see [RELEASE-SHELL-ONLY](docs/refactoring/decisions/RELEASE-SHELL-ONLY.md).

- `PhotoReview.exe`: the Win32 + Direct2D shell (single-instance prefix `PhotoReviewShell`). It has no WPF dependency; every secondary window is a native Win32 dialog: Settings (7 pages), Recovery, Diagnostics, Zoom prompt, Batch review, Skipped files, Action profiles and Benchmark. `PhotoReview.exe --smoke` creates the window and exits 0. Design record: [ADR 0010](docs/adr/0010-win32-direct2d-shell.md).
- Native AOT build of `PhotoReview.exe` (the main executable of the release zip): `tools/publish-release.ps1 -AotOnly -RequireAot` (needs the Visual Studio C++ build tools and a Windows SDK; CI artifact `release-publish-aot`). One 11 MB exe + native DLLs (about 19 MB, no .NET install needed), first image ~2.5x faster than R2R. It has the same secondary windows as the normal `PhotoReview.exe` (the WPF bridge was removed from the shell, WP-35 step 5).

Open a file or folder with `PhotoReview.exe <path>`: the first existing file opens and its folder is browsed; without a file, the first existing folder opens. The shell-only release folder is about 18 MB unpacked (measured 2026-10-15; the old two-executable zip was 17.6 MB and held 51 files).

Registering the shell for "Open with" is opt-in (ProgId `PhotoReview.Shell`; it does not change the default app of any file type and does not touch a WPF registration):

```powershell
.\deploy\install-photo-review-association.ps1 -Variant Shell -ExePath 'C:\path\to\PhotoReview.exe'   # asks you to type YES
.\deploy\uninstall-photo-review-association.ps1 -Variant Shell
```

Use `-WhatIf` to see what would be written; in a non-interactive host pass `-Force` to confirm.

### Languages

The UI ships in English and Vietnamese (Settings → Language; `auto` follows Windows). Texts live in plain JSON files that anyone can edit or extend without rebuilding — see [docs/TRANSLATING.md](docs/TRANSLATING.md).

| Language | Status |
|---|---|
| English (`en`) | built in, complete |
| Tiếng Việt (`vi`) | complete |

**Add your own language (e.g. Chinese) — no build needed:**

1. Settings → pick a language → **Export strings to translate**. This writes `<code>.todo.json` with every missing key, its English text and translator notes.
2. Create `zh.json` in `%LocalAppData%\PhotoReview\Languages\` (Settings → **Open languages folder**) with a `_meta` block (`"code": "zh"`, `"nativeName": "中文"`, `"plural": "none"` for languages without plural forms) and your translations.
3. Settings → **Reload translations**, then choose the language under **Language**. Untranslated keys fall back to English, so you can translate gradually.
4. Share it: open a pull request that adds the file to `src/PhotoReview.Core/Localization/Languages/`; run `tools/i18n-check.ps1` first.

Details, rules and the Vietnamese glossary: [docs/TRANSLATING.md](docs/TRANSLATING.md).

### Known Limitations

Explorer ordering depends on open folder windows and valid Shell snapshots; fallback ordering is used if Explorer is not ready or if the snapshot encounters an error or timeout. Contract tests do not guarantee GUI behavior, perceived first-image latency, or P95 timings; these conclusions require controlled runtime measurements. The update check is manual only: there is no automatic update, and it needs an internet connection and may fail when GitHub rate-limits requests.

---

<a name="tiếng-việt"></a>
## Tiếng Việt

PhotoReview là ứng dụng Windows để duyệt, so sánh và phân loại ảnh theo thứ tự Explorer. Gói phát hành chỉ có một exe: shell Win32 + Direct2D `PhotoReview.exe` (bản WPF cũ không còn được phát hành, xem [Exe duy nhất](#exe-duy-nhất-shell-win32)). Ứng dụng ưu tiên hiển thị ảnh nhanh, giữ thao tác file có thể phục hồi và xử lý dữ liệu cục bộ.

### Điểm chính

- Đọc thứ tự file từ Windows Explorer khi snapshot native hợp lệ; dùng thứ tự fallback trong lúc chờ hoặc khi Shell không sẵn sàng. Chế độ sắp xếp `Default` (thứ tự thư mục do file system trả về) và `Name A→Z / Z→A` (thứ tự của phần mềm) không truy vấn Explorer.
- Có chế độ Fast, Preview và Original; cache ảnh trong RAM/đĩa có giới hạn, preload có kiểm tra áp lực bộ nhớ.
- Delete chuyển file vào Recycle Bin; Move/Copy/Delete được ghi journal để hỗ trợ Undo và recovery.
- Hỗ trợ Compare, kiểm tra hash/kích thước tùy chọn, batch duplicate có bước xác nhận, zoom theo pixel nguồn (lăn chuột, click-to-zoom, pan bằng mũi tên, menu chuột phải Zoom), Fit/fullscreen và phím tắt.
- Ảnh và đường dẫn được xử lý cục bộ; diagnostics nội bộ chỉ bật theo cấu hình.
- Có nút kiểm tra cập nhật thủ công (Cài đặt → Chung → Cập nhật): chỉ khi bạn bấm, ứng dụng hỏi GitHub số phiên bản mới nhất và đưa liên kết tới trang tải về. Đây là tính năng duy nhất dùng mạng; không gửi gì về ảnh hoặc đường dẫn, và không tự tải hay tự cài đặt.

Xem [kiến trúc](docs/architecture.md) và [cơ chế load ảnh, bất biến an toàn, hướng dẫn benchmark](docs/APP-MECHANISMS-VI.md) trước khi sửa pipeline hoặc diễn giải kết quả hiệu năng.

### Yêu cầu

- Windows 10/11 x64.
- .NET 10 Windows Desktop Runtime cho bản framework-dependent; bản self-contained kèm runtime.
- Để build: .NET SDK 10.0.404 hoặc feature band mới hơn (`global.json`, `rollForward: latestFeature`). Build tự tải DLL native có ghim hash (`tools/fetch-native.ps1`, `tools/fetch-libraw.ps1`; xem [native/README.md](native/README.md)). Build Release coi warning là lỗi.
- Chỉ cho bản Native AOT tùy chọn của `PhotoReview.exe`: Visual Studio workload "Desktop development with C++" (MSVC x64) và Windows SDK.
- Các script trong `tools/` chạy được bằng Windows PowerShell 5.1 (`powershell.exe`); không cần PowerShell 7 (`pwsh`).

### Build, test và publish

```powershell
dotnet build PhotoReview.slnx -c Release
.\tools\verify-all.ps1
.\tools\publish-release.ps1
.\tools\verify-release.ps1 -ReleaseDirectory 'src/PhotoReview.App/bin/Release/net10.0-windows/publish'
```

`tools/publish-release.ps1` chỉ publish shell (`PhotoReview.exe`) vào một thư mục (thêm `-IncludeWpf` để publish thêm `PhotoReview.App.exe` WPF cũ từ mã nguồn; kiểm bằng `verify-release.ps1 -IncludeWpf`); thêm `-Aot` (thiếu MSVC thì bỏ qua và cảnh báo) hoặc `-RequireAot` (thiếu thì báo lỗi) để build thêm bản Native AOT tùy chọn của `PhotoReview.exe` vào thư mục anh em `publish-aot`. `src/PhotoReview.App/bin/Release/net10.0-windows/publish` (framework-dependent) là thư mục release cục bộ được hỗ trợ; CI build thư mục này (artifact `release-publish`) và bản AOT (artifact `release-publish-aot`), còn workflow Release zip bản AOT kèm thư mục framework-dependent trong `fallback/`. Test: `tools/verify-all.ps1` chạy cả tám project xUnit (thêm `-Parallel`, `-Hidden`); một project trên desktop ẩn: `.\tools\run-tests-hidden.ps1 tests/PhotoReview.Shell.Tests --filter "Category!=Manual&Category!=Native&Category!=Slow" --blame-hang --blame-hang-timeout 120s` (chi tiết: [docs/TESTING.md](docs/TESTING.md)). CI chạy test thành sáu job song song (`test-core`, `test-app`, `test-shell`, `test-shell-settings`, `test-integration`, `test-integration-slow`; build của test bỏ analyzer) cạnh `compile-gate` (cả solution, bật analyzer) và `build-publish`; job tổng hợp `build-test-publish` đòi tất cả ([CI-OPTIMIZE-ROUND2](docs/refactoring/decisions/CI-OPTIMIZE-ROUND2.md)). Verification cho self-contained dùng scripts và đường dẫn riêng trong `tools/`; một lần build/test thành công không thay thế benchmark hoặc GUI acceptance.

**Phát hành:** CI gắn tag cho mỗi lần merge vào `master` (`v2.0.N`) nhưng không tự tạo release. Người bảo trì chạy tay workflow **Release** (Actions → Release → Run workflow), nhập một tag có sẵn và chọn tạo dưới dạng **bản nháp (draft)** hay không (input `draft`, mặc định tắt). Workflow yêu cầu check CI của commit được tag đã thành công, rồi đính kèm zip framework-dependent cùng SHA256 của zip và exe, release notes tự sinh. Bản nháp không hiện công khai cho đến khi bấm **Publish** trong Releases.

**Lưu ý nâng cấp (bản hỗ trợ Camera RAW):** hỗ trợ Camera RAW được BẬT mặc định (`RawSupportEnabled`, RAW-70), nên `config.json` do bản cũ ghi (chưa có trường này) sẽ bắt đầu liệt kê các tệp RAW (CR2, CR3, NEF, ARW, DNG, RAF, ORF, RW2) trong thư mục được mở sau khi nâng cấp. Việc ghép cặp JPEG+RAW mặc định là `RawPairMode` = Separate, nghĩa là JPEG và RAW của cùng một bộ ảnh là hai mục riêng; có thể đổi trong **Cài đặt > Cặp ảnh JPEG+RAW**. Muốn quay về như trước, tắt **Cài đặt > Bật hỗ trợ định dạng Camera RAW**. Ứng dụng không hiện thông báo riêng cho việc này: chưa có cơ chế lưu "đã xem một lần" cho thông báo thông tin (hộp thoại khi khởi động cho `LastLoadRepairs` dành cho giá trị không hợp lệ đã được sửa ; cấu hình đã sửa được ghi lại một lần nên hộp thoại không lặp lại).

Lưu ý: `Microsoft.CodeAnalysis.CSharp` (generator Localization, `Directory.Packages.props`) không được mới hơn compiler của .NET SDK đang cài; chỉ nâng cùng lúc với SDK.

### Benchmark

```powershell
dotnet run --project tools/PhotoReview.Benchmark.Cli/PhotoReview.Benchmark.Cli.csproj -c Release -- --benchmark-list-profiles
dotnet run --project tools/PhotoReview.Benchmark.Cli/PhotoReview.Benchmark.Cli.csproj -c Release -- --benchmark-all 'C:\duong-dan\folder-anh' 'C:\duong-dan\ket-qua'
```

Giữ nguyên máy, fixture, viewport, mode và trạng thái cache khi so sánh.

### Cài đặt hiệu năng và hiển thị

- `DecoderBackend`: `WicDirect` mặc định (nhanh nhất, xem ADR 0001); có thể chọn `Wpf` hoặc `TurboJpeg`. Backend khác WPF tự fallback về WPF với lỗi codec được hỗ trợ.
- `ScalingQuality`: `HighQuality` mặc định cho chất lượng hiển thị; `Linear` giảm chi phí khi zoom/chuyển khung.
- `UseSourceBytesCache`: mặc định `false`. Khi bật, ứng dụng giữ byte nguồn trong RAM với quota 16 GiB để giảm đọc đĩa lặp lại; chỉ nên bật sau khi đo trên workload thực.

### File association (tùy chọn)

Đăng ký Open With cho bảy đuôi ảnh thường (`.jpg`, `.jpeg`, `.png`, `.bmp`, `.gif`, `.tif`, `.tiff`); script gỡ đăng ký xóa đúng bảy đuôi này. Các đuôi Camera RAW không được đăng ký: khi đã bật hỗ trợ Camera RAW trong Cài đặt, hãy mở tệp RAW bằng cách kéo thả vào cửa sổ hoặc mở thư mục chứa chúng. WebP/HEIC/HEIF (`.webp`, `.heic`, `.heif`, Cài đặt > WebP và HEIC/HEIF, mặc định bật) cũng không được đăng ký; chúng chỉ được giải mã qua codec của Windows (HEIC cần "HEIF Image Extensions" + "HEVC Video Extensions" từ Microsoft Store, xem Q-FMT-WEBP-HEIC):

```powershell
.\deploy\install-photo-review-association.ps1 -ExePath 'C:\duong-dan\PhotoReview.exe'   # yêu cầu gõ YES (-Force khi không tương tác)
```

Gỡ đăng ký:

```powershell
.\deploy\uninstall-photo-review-association.ps1
```

Script này cũng thêm mục **Browse with PhotoReview** vào menu chuột phải của thư mục (và của chỗ trống bên trong thư mục) trong Explorer; thêm `-NoFolderMenu` để bỏ qua. Chỉ cho tài khoản Windows hiện tại (HKCU, không cần quyền quản trị). Ứng dụng cũng tự thêm/gỡ được: Cài đặt → Chung → Tích hợp Explorer (và sửa lại đường dẫn khi ứng dụng bị di chuyển).

### Exe duy nhất (shell Win32)

Gói phát hành chỉ có MỘT ứng dụng, `PhotoReview.exe` bản Native AOT (không cần cài .NET); thư mục `fallback/` chứa cùng ứng dụng bản phụ thuộc framework, ReadyToRun (cần .NET 10 Runtime, Microsoft.NETCore.App 10.x; không cần Windows Desktop Runtime). Ứng dụng WPF (`PhotoReview.App.exe`, `Imaging.Wpf`, `App.WpfWindows`) không còn trong gói; vẫn build từ mã nguồn (`publish-release.ps1 -IncludeWpf`), xem [RELEASE-SHELL-ONLY](docs/refactoring/decisions/RELEASE-SHELL-ONLY.md).

- `PhotoReview.exe`: shell Win32 + Direct2D (prefix single-instance `PhotoReviewShell`). Không phụ thuộc WPF; mọi cửa sổ phụ là hộp thoại Win32 gốc: Settings (7 trang), Recovery, Diagnostics, Zoom prompt, Batch review, Skipped files, Action profiles và Benchmark. `PhotoReview.exe --smoke` tạo cửa sổ rồi thoát mã 0. Hồ sơ thiết kế: [ADR 0010](docs/adr/0010-win32-direct2d-shell.md).
- Bản Native AOT của `PhotoReview.exe` (exe chính trong zip phát hành): `tools/publish-release.ps1 -AotOnly -RequireAot` (cần Visual Studio C++ build tools và Windows SDK; artifact CI `release-publish-aot`). Một exe 11 MB + DLL native (khoảng 19 MB, không cần cài .NET), ảnh đầu nhanh hơn R2R khoảng 2,5 lần. Có đúng các cửa sổ phụ như `PhotoReview.exe` thường (cầu WPF đã gỡ khỏi shell, WP-35 GĐ5).

Mở tệp hoặc thư mục bằng `PhotoReview.exe <đường-dẫn>`: tệp tồn tại đầu tiên được mở và thư mục của nó được duyệt; không có tệp thì mở thư mục tồn tại đầu tiên. Thư mục phát hành chỉ shell khoảng 18 MB giải nén (đo 2026-10-15; gói hai exe cũ 17,6 MB, 51 tệp).

Đăng ký shell vào "Open with" là tùy chọn (ProgId `PhotoReview.Shell`; không đổi ứng dụng mặc định của loại tệp nào, không đụng đăng ký của bản WPF):

```powershell
.\deploy\install-photo-review-association.ps1 -Variant Shell -ExePath 'C:\duong-dan\PhotoReview.exe'   # yêu cầu gõ YES
.\deploy\uninstall-photo-review-association.ps1 -Variant Shell
```

Dùng `-WhatIf` để xem sẽ ghi gì; host không tương tác thì thêm `-Force` để xác nhận.

### Ngôn ngữ

Giao diện có English và Tiếng Việt (Cài đặt → Ngôn ngữ; `auto` theo Windows). Chữ nằm trong các file JSON thường, ai cũng sửa hoặc thêm ngôn ngữ được mà không cần build — xem [docs/TRANSLATING.md](docs/TRANSLATING.md).

**Thêm ngôn ngữ của bạn (ví dụ tiếng Trung), không cần build:**

1. Cài đặt → chọn ngôn ngữ → **Xuất chuỗi cần dịch**: tạo `<mã>.todo.json` gồm các key còn thiếu, câu English và ghi chú.
2. Tạo `zh.json` trong `%LocalAppData%\PhotoReview\Languages\` (Cài đặt → **Mở thư mục ngôn ngữ**) có khối `_meta` (`"code": "zh"`, `"nativeName": "中文"`, `"plural": "none"` cho ngôn ngữ không có số nhiều) và bản dịch.
3. Cài đặt → **Tải lại bản dịch**, rồi chọn ngôn ngữ trong **Ngôn ngữ**. Key chưa dịch tự hiện English nên dịch dần được.
4. Chia sẻ: mở pull request thêm file vào `src/PhotoReview.Core/Localization/Languages/`; nên chạy `tools/i18n-check.ps1` trước.

Chi tiết, quy tắc và bảng thuật ngữ: [docs/TRANSLATING.md](docs/TRANSLATING.md).

### Giới hạn cần biết

Thứ tự Explorer phụ thuộc cửa sổ/folder và snapshot Shell hợp lệ; fallback vẫn được dùng nếu Explorer chưa sẵn sàng hoặc snapshot lỗi/timeout. Contract tests không chứng minh GUI behavior, cảm nhận first-image latency hay P95; các kết luận đó cần phép đo runtime có kiểm soát. Kiểm tra cập nhật chỉ chạy thủ công: không có tự cập nhật, cần kết nối Internet và có thể lỗi khi GitHub giới hạn số yêu cầu.
