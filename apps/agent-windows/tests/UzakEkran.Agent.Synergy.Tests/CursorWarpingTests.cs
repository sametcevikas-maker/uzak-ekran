using System;
using System.Collections.Generic;
using System.Drawing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using Xunit;
using FluentAssertions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// Tests for cursor warping - proportional mapping accuracy across different screen configurations
/// </summary>
public class CursorWarpingTests
{
    private readonly Mock<ILogger<EdgeDetector>> _loggerMock;
    private readonly Mock<IOptions<SynergyConfig>> _configMock;
    private readonly Mock<IScreenLayoutManager> _layoutManagerMock;
    private readonly SynergyConfig _baseConfig;
    private readonly EdgeDetector _edgeDetector;

    public CursorWarpingTests()
    {
        _loggerMock = new Mock<ILogger<EdgeDetector>>();
        _baseConfig = new SynergyConfig
        {
            Enabled = true,
            WarpEnabled = true,
            EdgeThreshold = 5,
            DebounceMs = 50
        };
        _configMock = new Mock<IOptions<SynergyConfig>>();
        _configMock.Setup(c => c.Value).Returns(_baseConfig);
        _layoutManagerMock = new Mock<IScreenLayoutManager>();

        _edgeDetector = new EdgeDetector(_loggerMock.Object, _configMock.Object, _layoutManagerMock.Object);
    }

    [Theory]
    [InlineData(0.0, 0)]      // Top edge
    [InlineData(0.25, 270)]   // 25% down
    [InlineData(0.5, 540)]    // Middle
    [InlineData(0.75, 810)]   // 75% down
    [InlineData(1.0, 1080)]   // Bottom edge
    public void WarpPosition_LeftToRight_ProportionalMapping(double sourcePosition, int expectedY)
    {
        // Arrange - screen A (left) to screen B (right)
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-A"
        };

        screenA.Position = new ScreenPosition { RightOf = "screen-B" };
        screenB.Position = new ScreenPosition { LeftOf = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Calculate source Y coordinate
        var sourceY = (int)Math.Round(sourcePosition * screenA.Bounds.Height);

        // Act
        var result = _edgeDetector.CheckEdge(screenA.Bounds.Right - 1, sourceY); // Near right edge

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(screenB.Bounds.X); // Left edge of target
        result.TargetPosition.Y.Should().Be(expectedY);
        result.PositionOnEdge.Should().BeApproximately(sourcePosition, 0.02);
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.25, 270)]
    [InlineData(0.5, 540)]
    [InlineData(0.75, 810)]
    [InlineData(1.0, 1080)]
    public void WarpPosition_RightToLeft_ProportionalMapping(double sourcePosition, int expectedY)
    {
        // Arrange - screen B (right) to screen A (left)
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-B"
        };

        screenA.Position = new ScreenPosition { RightOf = "screen-B" };
        screenB.Position = new ScreenPosition { LeftOf = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-B", "left")).Returns(screenA);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-B");

        var sourceY = (int)Math.Round(sourcePosition * screenB.Bounds.Height);

        // Act
        var result = _edgeDetector.CheckEdge(screenB.Bounds.X + 1, sourceY); // Near left edge

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(screenA.Bounds.Right); // Right edge of target
        result.TargetPosition.Y.Should().Be(expectedY);
        result.PositionOnEdge.Should().BeApproximately(sourcePosition, 0.02);
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.25, 480)]
    [InlineData(0.5, 960)]
    [InlineData(0.75, 1440)]
    [InlineData(1.0, 1920)]
    public void WarpPosition_TopToBottom_ProportionalMapping(double sourcePosition, int expectedX)
    {
        // Arrange - screen A (top) to screen B (bottom)
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = -1080, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-A"
        };

        screenA.Position = new ScreenPosition { Below = "screen-B" };
        screenB.Position = new ScreenPosition { Above = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "bottom")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        var sourceX = (int)Math.Round(sourcePosition * screenA.Bounds.Width);

        // Act
        var result = _edgeDetector.CheckEdge(sourceX, screenA.Bounds.Bottom - 1); // Near bottom edge

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(expectedX);
        result.TargetPosition.Y.Should().Be(screenB.Bounds.Y); // Top edge of target
        result.PositionOnEdge.Should().BeApproximately(sourcePosition, 0.02);
    }

    [Theory]
    [InlineData(0.0, 0)]
    [InlineData(0.25, 480)]
    [InlineData(0.5, 960)]
    [InlineData(0.75, 1440)]
    [InlineData(1.0, 1920)]
    public void WarpPosition_BottomToTop_ProportionalMapping(double sourcePosition, int expectedX)
    {
        // Arrange - screen B (bottom) to screen A (top)
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = -1080, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-B"
        };

        screenA.Position = new ScreenPosition { Below = "screen-B" };
        screenB.Position = new ScreenPosition { Above = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-B", "top")).Returns(screenA);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-B");

        var sourceX = (int)Math.Round(sourcePosition * screenB.Bounds.Width);

        // Act
        var result = _edgeDetector.CheckEdge(sourceX, screenB.Bounds.Y + 1); // Near top edge

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(expectedX);
        result.TargetPosition.Y.Should().Be(screenA.Bounds.Bottom); // Bottom edge of target
        result.PositionOnEdge.Should().BeApproximately(sourcePosition, 0.02);
    }

    [Fact]
    public void WarpPosition_DifferentResolutions_ScalesProportionally()
    {
        // Arrange - 4K source (3840x2160) to 1080p target (1920x1080)
        var screen4K = new Screen
        {
            Id = "screen-4k",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 3840, Height = 2160 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 3840, Height = 2160 }
        };

        var screen1080p = new Screen
        {
            Id = "screen-1080p",
            Bounds = new RectInt32 { X = 3840, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screen4K, screen1080p },
            CurrentScreenId = "screen-4k"
        };

        screen4K.Position = new ScreenPosition { RightOf = "screen-1080p" };
        screen1080p.Position = new ScreenPosition { LeftOf = "screen-4k" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-4k", "right")).Returns(screen1080p);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-4k");

        // Act - 75% down on 4K screen (y = 1620)
        var result = _edgeDetector.CheckEdge(screen4K.Bounds.Right - 1, 1620);

        // Assert - should map to 75% down on 1080p (y = 810)
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(screen1080p.Bounds.X);
        result.TargetPosition.Y.Should().Be(810); // 0.75 * 1080
        result.PositionOnEdge.Should().BeApproximately(0.75, 0.02);
    }

    [Fact]
    public void WarpPosition_DifferentDpiScales_UsesVirtualCoordinates()
    {
        // Arrange - 2x DPI source to 1x DPI target
        var screenHiDPI = new Screen
        {
            Id = "screen-hidpi",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 3840, Height = 2160 }, // Virtual coords (2x)
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }, // Physical
            DpiScale = 2.0
        };

        var screenLoDPI = new Screen
        {
            Id = "screen-lodpi",
            Bounds = new RectInt32 { X = 3840, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            DpiScale = 1.0
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenHiDPI, screenLoDPI },
            CurrentScreenId = "screen-hidpi"
        };

        screenHiDPI.Position = new ScreenPosition { RightOf = "screen-lodpi" };
        screenLoDPI.Position = new ScreenPosition { LeftOf = "screen-hidpi" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-hidpi", "right")).Returns(screenLoDPI);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-hidpi");

        // Act - 50% down in virtual coords (y = 1080)
        var result = _edgeDetector.CheckEdge(screenHiDPI.Bounds.Right - 1, 1080);

        // Assert - should map to 50% on target (y = 540)
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.Y.Should().Be(540); // 0.5 * 1080
    }

    [Fact]
    public void WarpPosition_OffsetScreens_MapsCorrectly()
    {
        // Arrange - screen B is offset vertically relative to screen A
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 1920, Y = 540, Width = 1920, Height = 1080 }, // Offset down by 540
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-A"
        };

        screenA.Position = new ScreenPosition { RightOf = "screen-B" };
        screenB.Position = new ScreenPosition { LeftOf = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at top of screen A (y = 0), should map to top of screen B (y = 540)
        var result = _edgeDetector.CheckEdge(screenA.Bounds.Right - 1, 0);

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(screenB.Bounds.X);
        result.TargetPosition.Y.Should().Be(screenB.Bounds.Y); // Top of screen B (540)
    }

    [Fact]
    public void WarpPosition_PartialOverlap_MapsToOverlappingRegion()
    {
        // Arrange - screen B is taller, only partially overlaps with screen A
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = 540, Width = 1920, Height = 1080 }, // Lower half
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 2160 }, // Full height, double
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-A"
        };

        screenA.Position = new ScreenPosition { RightOf = "screen-B" };
        screenB.Position = new ScreenPosition { LeftOf = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at middle of screen A (y = 1080), which is 50% of screen A
        // Screen A spans 540-1620, middle is 1080, which is 50% position
        // Should map to 50% of screen B (y = 1080)
        var result = _edgeDetector.CheckEdge(screenA.Bounds.Right - 1, 1080);

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.Y.Should().Be(1080); // 50% of 2160
    }

    [Fact]
    public void WarpPosition_ZeroSizeScreen_HandlesGracefully()
    {
        // Arrange - degenerate screen with zero height
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 0 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 0 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-A"
        };

        screenA.Position = new ScreenPosition { RightOf = "screen-B" };
        screenB.Position = new ScreenPosition { LeftOf = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - should not crash
        var result = _edgeDetector.CheckEdge(screenA.Bounds.Right - 1, 0);

        // Assert - should handle gracefully (position defaults to 0.5)
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition.Y.Should().Be(540); // Default middle (0.5 * 1080)
    }

    [Fact]
    public void WarpPosition_ExtremeAspectRatios_HandlesCorrectly()
    {
        // Arrange - ultra-wide screen to portrait screen
        var screenUltraWide = new Screen
        {
            Id = "screen-ultrawide",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 5120, Height = 1440 }, // 32:9
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 5120, Height = 1440 }
        };

        var screenPortrait = new Screen
        {
            Id = "screen-portrait",
            Bounds = new RectInt32 { X = 5120, Y = 0, Width = 1080, Height = 1920 }, // 9:16
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1080, Height = 1920 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenUltraWide, screenPortrait },
            CurrentScreenId = "screen-ultrawide"
        };

        screenUltraWide.Position = new ScreenPosition { RightOf = "screen-portrait" };
        screenPortrait.Position = new ScreenPosition { LeftOf = "screen-ultrawide" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-ultrawide", "right")).Returns(screenPortrait);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-ultrawide");

        // Act - cursor at 25% from left (x = 1280) on ultra-wide, at right edge
        // Position on edge = 1280/1440 = 0.889 (using height for vertical edge)
        var result = _edgeDetector.CheckEdge(screenUltraWide.Bounds.Right - 1, 1280);

        // Assert - maps proportionally to portrait screen height
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        ((float)result.TargetPosition.Y).Should().BeApproximately(1707f, 10f); // 0.889 * 1920
    }

    [Fact]
    public void WarpPosition_NegativeCoordinates_WorksCorrectly()
    {
        // Arrange - screens with negative coordinates
        var screenA = new Screen
        {
            Id = "screen-A",
            Bounds = new RectInt32 { X = -1920, Y = -1080, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            Bounds = new RectInt32 { X = 0, Y = -1080, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 }
        };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB },
            CurrentScreenId = "screen-A"
        };

        screenA.Position = new ScreenPosition { RightOf = "screen-B" };
        screenB.Position = new ScreenPosition { LeftOf = "screen-A" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at middle of screen A
        var result = _edgeDetector.CheckEdge(screenA.Bounds.Right - 1, -540); // Middle Y

        // Assert
        result.Should().NotBeNull();
        result!.TargetPosition.Should().NotBeNull();
        result.TargetPosition.X.Should().Be(screenB.Bounds.X);
        result.TargetPosition.Y.Should().Be(-540); // Same relative position
    }

    [Fact]
    public void WarpPosition_MultiHop_SequentialWarps()
    {
        // Arrange - 3 screens in a row: A -> B -> C
        var screenA = new Screen { Id = "A", Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 } };
        var screenB = new Screen { Id = "B", Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 } };
        var screenC = new Screen { Id = "C", Bounds = new RectInt32 { X = 3840, Y = 0, Width = 1920, Height = 1080 } };

        var layout = new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB, screenC },
            CurrentScreenId = "A"
        };

        screenA.Position = new ScreenPosition { RightOf = "B" };
        screenB.Position = new ScreenPosition { LeftOf = "A", RightOf = "C" };
        screenC.Position = new ScreenPosition { LeftOf = "B" };

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("A", "right")).Returns(screenB);
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("B", "right")).Returns(screenC);
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);

        _edgeDetector.UpdateLayout(layout, "A");

        // Act - First hop: A -> B at 25% position
        var result1 = _edgeDetector.CheckEdge(screenA.Bounds.Right - 1, 270);
        result1.Should().NotBeNull();
        result1!.TargetScreenId.Should().Be("B");
        result1.TargetPosition.Y.Should().Be(270);

        // Simulate moving to screen B
        _edgeDetector.UpdateLayout(layout, "B");

        // Act - Second hop: B -> C at same proportional position
        var result2 = _edgeDetector.CheckEdge(screenB.Bounds.Right - 1, 270);
        result2.Should().NotBeNull();
        result2!.TargetScreenId.Should().Be("C");
        result2.TargetPosition.Y.Should().Be(270);
    }
}
