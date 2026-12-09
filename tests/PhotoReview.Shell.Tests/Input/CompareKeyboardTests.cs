using PhotoReview.App.Input;
using PhotoReview.Shell.Win32.Input;
using PhotoReview.Shell.Win32.Viewing;

namespace PhotoReview.Shell.Tests.Input;

/// <summary>
/// COMPARE-KEYBOARD-SELECT: Tab / Shift+Tab move the keyboard focus between the compare panes (wrapping), Enter/Space select the
/// focused pane. Pure navigator tests plus the key path of <see cref="ShellInput"/> on a window-less rig.
/// </summary>
public sealed class CompareKeyboardTests
{
    private static int Vk(KeyId key) => PhotoReview.App.Input.KeyIdMapping.ToVirtualKey(key);

    private static CompareKeyResult Press(CompareKeyboardNavigator nav, KeyId key, KeyModifiers mods = KeyModifiers.None,
        bool visible = true, bool left = true, bool right = true) => nav.Handle(key, mods, visible, left, right);

    [Fact]
    public void Tab_FromNoFocus_FocusesLeft_ThenRight_ThenWrapsToLeft()
    {
        var nav = new CompareKeyboardNavigator();

        Assert.True(Press(nav, KeyId.Tab).FocusChanged);
        Assert.Equal(CompareSide.Left, nav.Focused);
        Press(nav, KeyId.Tab);
        Assert.Equal(CompareSide.Right, nav.Focused);
        Press(nav, KeyId.Tab);
        Assert.Equal(CompareSide.Left, nav.Focused);
    }

    [Fact]
    public void ShiftTab_FromNoFocus_FocusesRight_ThenWrapsBackwards()
    {
        var nav = new CompareKeyboardNavigator();

        Press(nav, KeyId.Tab, KeyModifiers.Shift);
        Assert.Equal(CompareSide.Right, nav.Focused);
        Press(nav, KeyId.Tab, KeyModifiers.Shift);
        Assert.Equal(CompareSide.Left, nav.Focused);
        Press(nav, KeyId.Tab, KeyModifiers.Shift);
        Assert.Equal(CompareSide.Right, nav.Focused);
    }

    [Theory]
    [InlineData(KeyId.Enter)]
    [InlineData(KeyId.Space)]
    public void EnterAndSpace_SelectTheFocusedPane_AndOnlyThen(KeyId key)
    {
        var nav = new CompareKeyboardNavigator();
        Assert.False(Press(nav, key).Handled); // nothing focused: the key stays the user's shortcut
        Press(nav, KeyId.Tab, KeyModifiers.Shift); // Right

        var result = Press(nav, key);

        Assert.True(result.Handled);
        Assert.Equal(CompareSide.Right, result.Select);
        Assert.Equal(CompareSide.Right, nav.Focused);
    }

    [Fact]
    public void OtherKeys_AndTabWithOtherModifiers_AreIgnored()
    {
        var nav = new CompareKeyboardNavigator();
        Press(nav, KeyId.Tab);

        Assert.False(Press(nav, KeyId.A).Handled);
        Assert.False(Press(nav, KeyId.Tab, KeyModifiers.Control).Handled);
        Assert.False(Press(nav, KeyId.Tab, KeyModifiers.Alt).Handled);
        Assert.Equal(CompareSide.Left, nav.Focused);
    }

    [Fact]
    public void CompareHidden_IgnoresKeys_AndDropsTheFocus()
    {
        var nav = new CompareKeyboardNavigator();
        Press(nav, KeyId.Tab);

        var result = Press(nav, KeyId.Tab, visible: false);

        Assert.False(result.Handled);
        Assert.True(result.FocusChanged);
        Assert.Null(nav.Focused);
        Assert.False(nav.OwnsActivationKeys(KeyModifiers.None, true, true, true));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnePane_TabKeepsTheFocusOnIt_AndShiftTabToo(bool left, bool right)
    {
        var nav = new CompareKeyboardNavigator();

        Press(nav, KeyId.Tab, left: left, right: right);
        Press(nav, KeyId.Tab, left: left, right: right);
        var back = Press(nav, KeyId.Tab, KeyModifiers.Shift, left: left, right: right);

        Assert.True(back.Handled);
        Assert.False(back.FocusChanged);
        Assert.Equal(left ? CompareSide.Left : CompareSide.Right, nav.Focused);
    }

    [Fact]
    public void NoPaneAvailable_DoesNothing()
    {
        var nav = new CompareKeyboardNavigator();

        Assert.False(Press(nav, KeyId.Tab, left: false, right: false).Handled);
        Assert.Null(nav.Focused);
    }

    [Fact]
    public void FocusedPaneLosingItsImage_MovesOrDropsTheFocus()
    {
        var nav = new CompareKeyboardNavigator();
        Press(nav, KeyId.Tab, KeyModifiers.Shift); // Right
        Assert.False(nav.OwnsActivationKeys(KeyModifiers.None, true, true, false));

        Assert.False(Press(nav, KeyId.Enter, right: false).Handled); // pane gone: Enter is a shortcut again
        Assert.Null(nav.Focused);
    }

    [Theory]
    [InlineData(KeyId.Enter, KeyModifiers.Control)]
    [InlineData(KeyId.Enter, KeyModifiers.Shift)]
    [InlineData(KeyId.Space, KeyModifiers.Control)]
    [InlineData(KeyId.Space, KeyModifiers.Shift)]
    public void ModifiedEnterAndSpace_AreNotPaneKeys_SoUserShortcutsStillReachTheRouter(KeyId key, KeyModifiers mods)
    {
        var nav = new CompareKeyboardNavigator();
        Press(nav, KeyId.Tab); // Left focused

        Assert.False(nav.OwnsActivationKeys(mods, true, true, true));
        var result = Press(nav, key, mods);

        Assert.False(result.Handled);
        Assert.Null(result.Select);
        Assert.True(nav.OwnsActivationKeys(KeyModifiers.None, true, true, true));
    }

    [Theory]
    [InlineData(KeyId.Enter)]
    [InlineData(KeyId.Space)]
    public void FocusedPaneLosingItsImage_ReportsFocusChanged_EvenOnANonTabKey(KeyId key)
    {
        var nav = new CompareKeyboardNavigator();
        Press(nav, KeyId.Tab, KeyModifiers.Shift); // Right

        var result = Press(nav, key, right: false);

        Assert.False(result.Handled);
        Assert.True(result.FocusChanged);
        Assert.Null(nav.Focused);
    }

    [Fact]
    public void Revalidate_DropsAFocusOnAPaneThatLostItsImage_AndReportsItOnce()
    {
        var nav = new CompareKeyboardNavigator();
        Press(nav, KeyId.Tab, KeyModifiers.Shift); // Right

        Assert.False(nav.Revalidate(true, true, true));
        Assert.True(nav.Revalidate(true, true, false));
        Assert.Null(nav.Focused);
        Assert.False(nav.Revalidate(true, true, false));
    }

    // ---- ShellInput key path ----

    [Fact]
    public void ShellInput_TabThenEnter_SelectsThePaneThroughTheHost()
    {
        using var rig = new InputRig();
        rig.Host.IsCompareVisible = true;
        var changes = 0;
        rig.Input.CompareFocusChanged += (_, _) => changes++;

        var (tab, _) = rig.KeyDown(Vk(KeyId.Tab));
        var (enter, _) = rig.KeyDown(Vk(KeyId.Enter));

        Assert.True(tab);
        Assert.True(enter);
        Assert.Equal(CompareSide.Left, rig.Input.CompareFocus);
        Assert.Equal([CompareSide.Left], rig.Host.SelectedPanes);
        Assert.Equal(1, changes);
        Assert.Empty(rig.Host.Commands);
    }

    [Fact]
    public void ShellInput_SpaceWithoutFocusedPane_StaysTheSkipShortcut()
    {
        using var rig = new InputRig();
        rig.Host.IsCompareVisible = true;

        rig.KeyDown(Vk(KeyId.Space));

        Assert.Equal([new ReviewCommand(ReviewCommandType.Skip)], rig.Host.Commands);
        Assert.Empty(rig.Host.SelectedPanes);
    }

    [Fact]
    public void ShellInput_SpaceOnFocusedPane_SelectsInsteadOfSkip()
    {
        using var rig = new InputRig();
        rig.Host.IsCompareVisible = true;
        rig.KeyDown(Vk(KeyId.Tab));
        rig.KeyDown(Vk(KeyId.Tab)); // Right

        rig.KeyDown(Vk(KeyId.Space));

        Assert.Equal([CompareSide.Right], rig.Host.SelectedPanes);
        Assert.Empty(rig.Host.Commands);
    }

    [Fact]
    public void ShellInput_TabWhileCompareIsOff_IsNotHandled()
    {
        using var rig = new InputRig();

        var (handled, _) = rig.KeyDown(Vk(KeyId.Tab));

        Assert.False(handled);
        Assert.Null(rig.Input.CompareFocus);
    }

    [Fact]
    public void Tab_IsReservedSoNoUserShortcutCanClashWithPaneNavigation()
    {
        Assert.True(PhotoReview.App.Services.ShortcutKeyName.IsReserved(KeyId.Tab));
        Assert.False(PhotoReview.App.Services.ShortcutKeyName.TryParse("Tab", out _));
    }

    [Fact]
    public void ShellInput_UserShortcutOnEnter_StaysACommandUntilAPaneIsFocused()
    {
        using var rig = new InputRig();
        rig.Host.IsCompareVisible = true;

        rig.KeyDown(Vk(KeyId.Enter));

        Assert.Equal(ReviewCommandType.RunAction, Assert.Single(rig.Host.Commands).Type); // default Enter = move to folder 2
        Assert.Empty(rig.Host.SelectedPanes);
    }
    [Fact]
    public void ShellInput_ResetCompareFocus_ClearsItAndRaisesOnce()
    {
        using var rig = new InputRig();
        rig.Host.IsCompareVisible = true;
        rig.KeyDown(Vk(KeyId.Tab));
        var changes = 0;
        rig.Input.CompareFocusChanged += (_, _) => changes++;

        rig.Input.ResetCompareFocus();
        rig.Input.ResetCompareFocus();

        Assert.Null(rig.Input.CompareFocus);
        Assert.Equal(1, changes);
    }
}
