using PhotoReview.Shell.Win32.Overlay;

namespace PhotoReview.Shell.Tests.Overlay;

/// <summary>perf R5/R6: the overlay does no work for input that cannot change anything.</summary>
[Trait("Category", "HotPath")]
public sealed class OverlayIdleWorkTests
{
    [Fact]
    public void Update_WithAValueEqualModel_RequestsNoFrame_AndAChangedModelStillDoes()
    {
        using var rig = new OverlayRig();
        rig.Update(m => m with { HasImages = true, StatusPanelVisible = true, StatusText = "a.jpg" });
        var before = rig.RenderRequests;

        rig.Overlay.Update(rig.Overlay.Model with { });      // an equal copy, as RefreshOverlayModel builds after an unrelated property change
        rig.Overlay.Update(rig.Overlay.Model with { });

        Assert.Equal(before, rig.RenderRequests);

        rig.Update(m => m with { StatusText = "b.jpg" });

        Assert.Equal(before + 1, rig.RenderRequests);
    }

    [Fact]
    public void TooltipRelayGate_PointerFarFromEveryTool_NeverRelays()
    {
        var gate = new TooltipRelayGate();
        gate.Set([(10, 10, 50, 40), (60, 10, 100, 40)]);
        Assert.True(gate.ShouldRelayMove(500, 400));          // the first move after a Set settles the control once
        var relays = 0;

        for (var i = 0; i < 1000; i++)
        {
            if (gate.ShouldRelayMove(300 + (i % 100), 200 + (i % 50)))
            {
                relays++;
            }
        }

        Assert.Equal(0, relays);
    }

    [Fact]
    public void TooltipRelayGate_EnteringMovingInsideAndLeavingATool_RelaysEachAndTheFirstMoveOutside()
    {
        var gate = new TooltipRelayGate();
        gate.Set([(10, 10, 50, 40)]);
        gate.ShouldRelayMove(500, 400);                       // settle

        Assert.True(gate.ShouldRelayMove(10, 10));            // enter (left/top inclusive)
        Assert.True(gate.ShouldRelayMove(30, 20));            // move inside
        Assert.True(gate.ShouldRelayMove(50, 20));            // right edge is exclusive: leaves -> relayed so the tip hides
        Assert.False(gate.ShouldRelayMove(51, 20));           // further moves outside: nothing
        Assert.False(gate.ShouldRelayMove(700, 500));
        Assert.True(gate.ShouldRelayMove(49, 39));            // back inside
    }

    [Fact]
    public void TooltipRelayGate_WithoutTools_NeverRelays()
    {
        var gate = new TooltipRelayGate();
        gate.Set([]);

        Assert.False(gate.ShouldRelayMove(5, 5));
    }
}
