namespace PhotoReview.App.Services;

/// <summary>
/// C-13 (NO-WPF-EXEC-PLAN mục 5): hỏi mức zoom tuỳ chọn; Trả null khi người dùng huỷ.
/// Thực thi: <c>Win32ZoomPromptService</c> của shell.
/// </summary>
public interface IZoomPromptService
{
    int? PromptCustomZoom(int currentPercent);
}
