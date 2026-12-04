using System.Runtime.InteropServices;

namespace PhotoReview.Shell.Interop;

// WP-13a: P/Invoke comctl32.dll (TaskDialogIndirect). Cần manifest Common-Controls v6 (đã khai báo ở WP-01).
internal static unsafe partial class Comctl32
{
    // TDCBF_* (TASKDIALOG_COMMON_BUTTON_FLAGS)
    public const uint TdcbfOkButton = 0x0001;
    public const uint TdcbfYesButton = 0x0002;
    public const uint TdcbfNoButton = 0x0004;

    // TDF_* (TASKDIALOG_FLAGS)
    public const uint TdfAllowDialogCancellation = 0x0008;

    // TD_*_ICON (MAKEINTRESOURCE(-n)) cho MainIcon/FooterIcon
    public const nint TdWarningIcon = -1;
    public const nint TdInformationIcon = -3;

    /// <summary>HRESULT TaskDialogIndirect. Các con trỏ nullable (button/radio/verification) có thể là null.</summary>
    [LibraryImport("comctl32.dll", EntryPoint = "TaskDialogIndirect")]
    public static partial int TaskDialogIndirect(TaskDialogConfig* config, int* button, int* radioButton, int* verificationChecked);
}
