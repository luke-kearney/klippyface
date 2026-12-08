using Klippyface.Server.Models;

namespace Klippyface.Server.Tests;

/// <summary>A node's brightness scales each display's own; the node gets the result per display.</summary>
public class BrightnessTests
{
    [Theory]
    [InlineData(100, 100, 2, 100)]
    [InlineData(100, 50, 2, 50)]
    [InlineData(50, 50, 2, 25)]
    [InlineData(50, 100, 2, 50)]
    [InlineData(35, 35, 2, 12)]   // 12.25
    [InlineData(50, 5, 3, 3)]     // 2.5 rounds up, never down to off
    [InlineData(0, 100, 2, 0)]
    [InlineData(150, -20, 2, 0)]  // out-of-range values are clamped
    public void Node_brightness_scales_each_display(int node, int display, int displays, int expected) =>
        Assert.Equal(expected, NodeDisplay.EffectiveBrightness(node, display, displays));

    [Theory]
    [InlineData(50, 20, 50)]   // the display's own value is ignored: only the node's slider is offered
    [InlineData(100, 0, 100)]
    public void A_nodes_only_display_follows_the_node(int node, int display, int expected) =>
        Assert.Equal(expected, NodeDisplay.EffectiveBrightness(node, display, 1));
}
