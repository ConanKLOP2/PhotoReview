param(
    # Which registration to remove: 'Shell' (default) = ProgId "PhotoReview.Shell" + folder key "PhotoReview.Shell";
    # 'Wpf' = cleanup of the removed WPF app: ProgId "PhotoReview.App" + folder key "PhotoReview" (a registration made by
    # an older release). The folder key "PhotoReview" is also one the shell's own Explorer integration may use, so with 'Wpf'
    # it is removed only when its command points at PhotoReview.App.exe (the old WPF app); a "PhotoReview" verb that
    # points at PhotoReview.exe is left alone. Never both variants at once, never a neighbour key.
    [ValidateSet('Wpf', 'Shell')]
    [string]$Variant = 'Shell',

    # Registry root to clean. Default = the real per-user classes. Tests pass a private key.
    [string]$ClassesPath = 'HKCU:\Software\Classes'
)

$ErrorActionPreference = 'Stop'
if ($Variant -eq 'Shell') { $progId = 'PhotoReview.Shell'; $verbKey = 'PhotoReview.Shell' }
else { $progId = 'PhotoReview.App'; $verbKey = 'PhotoReview' }
$classes = $ClassesPath.TrimEnd('\')

foreach ($extension in '.jpg', '.jpeg', '.png', '.bmp', '.gif', '.tif', '.tiff') {
    $openWith = Join-Path $classes "$extension\OpenWithProgids"
    if (Test-Path -LiteralPath $openWith) {
        Remove-ItemProperty -LiteralPath $openWith -Name $progId -ErrorAction SilentlyContinue
    }
}

$progPath = Join-Path $classes $progId
if (Test-Path -LiteralPath $progPath) {
    Remove-Item -LiteralPath $progPath -Recurse -Force
}

# The Explorer folder command "Browse with PhotoReview": only these two keys, never their neighbours.
# The Wpf variant owns the shared key name "PhotoReview" only while its command still launches the old PhotoReview.App.exe.
foreach ($verb in "Directory\shell\$verbKey", "Directory\Background\shell\$verbKey") {
    $verbPath = Join-Path $classes $verb
    if (-not (Test-Path -LiteralPath $verbPath)) { continue }
    if ($Variant -eq 'Wpf') {
        $commandPath = Join-Path $verbPath 'command'
        $command = $null
        if (Test-Path -LiteralPath $commandPath) { $command = (Get-Item -LiteralPath $commandPath).GetValue('') }
        if (-not ($command -is [string]) -or $command -notmatch '(?i)PhotoReview\.App\.exe') {
            Write-Host "Kept $verb : its command does not point at PhotoReview.App.exe."
            continue
        }
    }
    Remove-Item -LiteralPath $verbPath -Recurse -Force
}

Write-Host "Photo Review ($Variant) file association and Explorer folder menu removed for the current Windows user."
Write-Host 'Published files and source files were not deleted.'
