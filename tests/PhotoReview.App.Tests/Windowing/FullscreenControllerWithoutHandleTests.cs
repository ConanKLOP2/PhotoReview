using PhotoReview.App.Windowing;

namespace PhotoReview.App.Tests.Windowing;

/// <summary>
/// <see cref="FullscreenController"/> without an OS window handle: there is nothing to flip with SetWindowPos, so Enter/Exit ask the
/// host to change the window state itself. The handle-based path is covered by the shell tests.
/// </summary>
public sealed class FullscreenControllerWithoutHandleTests
{
    [Theory]
    [InlineData(WindowShowState.Normal, WindowShowState.Normal)]
    [InlineData(WindowShowState.Maximized, WindowShowState.Maximized)]
    [InlineData(WindowShowState.Minimized, WindowShowState.Normal)]
    public void Enter_WithoutAHandle_AsksForMaximized_AndRemembersTheStateBefore(WindowShowState before, WindowShowState remembered)
    {
        var controller = new FullscreenController();

        controller.Enter(0, before);

        Assert.Equal(remembered, controller.StateBefore);
        Assert.True(controller.EnterNeedsMaximizedState);
        Assert.Null(controller.NormalBounds); // no OS window, so no restore rect was saved
    }

    [Theory]
    [InlineData(WindowShowState.Normal)]
    [InlineData(WindowShowState.Maximized)]
    public void Exit_WithoutAHandle_AsksForTheSavedStateToBeRestored(WindowShowState before)
    {
        var controller = new FullscreenController();
        controller.Enter(0, before);

        controller.Exit(0);

        Assert.True(controller.ExitNeedsStateRestore);
        Assert.Equal(before, controller.StateBefore);
    }
}
