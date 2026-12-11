using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using Xunit;
using FluentAssertions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// Tests for EdgeDetector - edge detection at boundaries, corners, multi-monitor scenarios
/// </summary>
public class EdgeDetectorTests
{
    private readonly Mock<ILogger<EdgeDetector>> _loggerMock;
    private readonly Mock<IOptions<SynergyConfig>> _configMock;
    private readonly Mock<IScreenLayoutManager> _layoutManagerMock;
    private readonly SynergyConfig _testConfig;
    private readonly EdgeDetector _edgeDetector;

    public EdgeDetectorTests()
    {
        _loggerMock = new Mock<ILogger<EdgeDetector>>();
        _testConfig = CreateTestConfig();
        _configMock = new Mock<IOptions<SynergyConfig>>();
        _configMock.Setup(c => c.Value).Returns(_testConfig);
        _layoutManagerMock = new Mock<IScreenLayoutManager>();

        _edgeDetector = new EdgeDetector(_loggerMock.Object, _configMock.Object, _layoutManagerMock.Object);
    }

    private SynergyConfig CreateTestConfig()
    {
        return new SynergyConfig
        {
            Enabled = true,
            WarpEnabled = true,
            EdgeThreshold = 5,
            DebounceMs = 50,
            Layout = CreateTestLayout()
        };
    }

    private ScreenLayout CreateTestLayout()
    {
        var screenA = new Screen
        {
            Id = "screen-A",
            ComputerId = "computer-A",
            Name = "Screen A (Left)",
            Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            Position = new ScreenPosition { RightOf = "screen-B" },
            DpiScale = 1.0,
            IsPrimary = true
        };

        var screenB = new Screen
        {
            Id = "screen-B",
            ComputerId = "computer-B",
            Name = "Screen B (Right)",
            Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            Position = new ScreenPosition { LeftOf = "screen-A" },
            DpiScale = 1.0,
            IsPrimary = false
        };

        var screenC = new Screen
        {
            Id = "screen-C",
            ComputerId = "computer-A",
            Name = "Screen C (Top)",
            Bounds = new RectInt32 { X = 0, Y = -1080, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            Position = new ScreenPosition { Below = "screen-A" },
            DpiScale = 1.0,
            IsPrimary = false
        };

        var screenD = new Screen
        {
            Id = "screen-D",
            ComputerId = "computer-B",
            Name = "Screen D (Bottom)",
            Bounds = new RectInt32 { X = 0, Y = 1080, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            Position = new ScreenPosition { Above = "screen-A" },
            DpiScale = 1.0,
            IsPrimary = false
        };

        return new ScreenLayout
        {
            Screens = new List<Screen> { screenA, screenB, screenC, screenD },
            CurrentScreenId = "screen-A",
            Version = 1
        };
    }

    [Fact]
    public void CheckEdge_AtLeftEdge_ReturnsEdgeDetectionResult()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "left")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at x=3 (within 5px threshold of left edge at x=0)
        var result = _edgeDetector.CheckEdge(3, 540);

        // Assert
        result.Should().NotBeNull();
        result!.AtEdge.Should().BeTrue();
        result.Edge.Should().Be("left");
        result.TargetScreenId.Should().Be("screen-B");
        result.PositionOnEdge.Should().BeApproximately(0.5, 0.01);
        result.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(1920 + 1920); // Right edge of screen-B
        ((float)result.TargetPosition.Y).Should().BeApproximately(540f, 1f);
    }

    [Fact]
    public void CheckEdge_AtRightEdge_ReturnsEdgeDetectionResult()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at x=1917 (within 5px threshold of right edge at x=1920)
        var result = _edgeDetector.CheckEdge(1917, 540);

        // Assert
        result.Should().NotBeNull();
        result!.AtEdge.Should().BeTrue();
        result.Edge.Should().Be("right");
        result.TargetScreenId.Should().Be("screen-B");
        result.PositionOnEdge.Should().BeApproximately(0.5, 0.01);
        result.TargetPosition.Should().NotBeNull();
        result.TargetPosition!.X.Should().Be(1920); // Left edge of screen-B
        ((float)result.TargetPosition.Y).Should().BeApproximately(540f, 1f);
    }

    [Fact]
    public void CheckEdge_AtTopEdge_ReturnsEdgeDetectionResult()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "top")).Returns(layout.Screens.First(s => s.Id == "screen-C"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at y=-1075 (within 5px threshold of top edge at y=-1080)
        var result = _edgeDetector.CheckEdge(960, -1075);

        // Assert
        result.Should().NotBeNull();
        result!.AtEdge.Should().BeTrue();
        result.Edge.Should().Be("top");
        result.TargetScreenId.Should().Be("screen-C");
        result.PositionOnEdge.Should().BeApproximately(0.5, 0.01);
        result.TargetPosition.Should().NotBeNull();
        ((float)result.TargetPosition!.X).Should().BeApproximately(960f, 1f);
        result.TargetPosition.Y.Should().Be(-1080 + 1080); // Bottom edge of screen-C
    }

    [Fact]
    public void CheckEdge_AtBottomEdge_ReturnsEdgeDetectionResult()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "bottom")).Returns(layout.Screens.First(s => s.Id == "screen-D"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at y=1075 (within 5px threshold of bottom edge at y=1080)
        var result = _edgeDetector.CheckEdge(960, 1075);

        // Assert
        result.Should().NotBeNull();
        result!.AtEdge.Should().BeTrue();
        result.Edge.Should().Be("bottom");
        result.TargetScreenId.Should().Be("screen-D");
        result.PositionOnEdge.Should().BeApproximately(0.5, 0.01);
        result.TargetPosition.Should().NotBeNull();
        ((float)result.TargetPosition!.X).Should().BeApproximately(960f, 1f);
        result.TargetPosition.Y.Should().Be(1080); // Top edge of screen-D
    }

    [Fact]
    public void CheckEdge_NotNearEdge_ReturnsNull()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor in center of screen (far from edges)
        var result = _edgeDetector.CheckEdge(960, 540);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void CheckEdge_DisabledConfig_ReturnsNull()
    {
        // Arrange
        _configMock.Setup(c => c.Value).Returns(new SynergyConfig { Enabled = false, WarpEnabled = true, EdgeThreshold = 5, DebounceMs = 50 });
        var layout = _testConfig.Layout;
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act
        var result = _edgeDetector.CheckEdge(3, 540);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void CheckEdge_WarpDisabled_ReturnsNull()
    {
        // Arrange
        _configMock.Setup(c => c.Value).Returns(new SynergyConfig { Enabled = true, WarpEnabled = false, EdgeThreshold = 5, DebounceMs = 50 });
        var layout = _testConfig.Layout;
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act
        var result = _edgeDetector.CheckEdge(3, 540);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void CheckEdge_CornerTopLeft_DetectsLeftEdgeFirst()
    {
        // Arrange - top-left corner, should detect left edge (priority order)
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "left")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at top-left corner (x=3, y=3)
        var result = _edgeDetector.CheckEdge(3, 3);

        // Assert - should detect left edge (x check comes before y check)
        result.Should().NotBeNull();
        result!.Edge.Should().Be("left");
    }

    [Fact]
    public void CheckEdge_CornerTopRight_DetectsRightEdgeFirst()
    {
        // Arrange - top-right corner
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at top-right corner (x=1917, y=3)
        var result = _edgeDetector.CheckEdge(1917, 3);

        // Assert
        result.Should().NotBeNull();
        result!.Edge.Should().Be("right");
    }

    [Fact]
    public void CheckEdge_MultiMonitorGrid_3x3_NavigatesCorrectly()
    {
        // Arrange - 3x3 grid of screens
        var layout = Create3x3GridLayout();
        _edgeDetector.UpdateLayout(layout, "screen-center");

        // Configure mock for each direction from center
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-center", "left")).Returns(layout.Screens.First(s => s.Id == "screen-left"));
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-center", "right")).Returns(layout.Screens.First(s => s.Id == "screen-right"));
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-center", "top")).Returns(layout.Screens.First(s => s.Id == "screen-top"));
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-center", "bottom")).Returns(layout.Screens.First(s => s.Id == "screen-bottom"));

        // Act & Assert - Left
        // The center screen spans x 1920..3840, y 0..1080 in virtual coordinates.
        var leftResult = _edgeDetector.CheckEdge(1923, 540);
        leftResult.Should().NotBeNull();
        leftResult!.TargetScreenId.Should().Be("screen-left");

        // Act & Assert - Right
        var rightResult = _edgeDetector.CheckEdge(3837, 540);
        rightResult.Should().NotBeNull();
        rightResult!.TargetScreenId.Should().Be("screen-right");

        // Act & Assert - Top
        var topResult = _edgeDetector.CheckEdge(2880, 3);
        topResult.Should().NotBeNull();
        topResult!.TargetScreenId.Should().Be("screen-top");

        // Act & Assert - Bottom
        var bottomResult = _edgeDetector.CheckEdge(2880, 1077);
        bottomResult.Should().NotBeNull();
        bottomResult!.TargetScreenId.Should().Be("screen-bottom");
    }

    [Fact]
    public void CheckEdge_DifferentDpiScales_CalculatesProportionalPositionCorrectly()
    {
        // Arrange - screen with 2x DPI scaling
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-A",
                    ComputerId = "computer-A",
                    Name = "Screen A (2x DPI)",
                    Bounds = new RectInt32 { X = 0, Y = 0, Width = 3840, Height = 2160 }, // 2x virtual
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { RightOf = "screen-B" },
                    DpiScale = 2.0,
                    IsPrimary = true
                },
                new Screen
                {
                    Id = "screen-B",
                    ComputerId = "computer-B",
                    Name = "Screen B (1x DPI)",
                    Bounds = new RectInt32 { X = 3840, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { LeftOf = "screen-A" },
                    DpiScale = 1.0,
                    IsPrimary = false
                }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };

        _configMock.Setup(c => c.Value).Returns(new SynergyConfig
        {
            Enabled = true,
            WarpEnabled = true,
            EdgeThreshold = 10, // Larger threshold for HiDPI
            DebounceMs = 50,
            Layout = layout
        });

        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "right")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor at 90% down the right edge (virtual coords: x=3830, y=1944)
        var result = _edgeDetector.CheckEdge(3830, 1944);

        // Assert - position should be proportional (0.9) on target screen
        result.Should().NotBeNull();
        result!.PositionOnEdge.Should().BeApproximately((float)0.9, (float)0.02);
        ((float)result.TargetPosition!.Y).Should().BeApproximately(972f, 10f); // 0.9 * 1080 = 972 on 1x DPI target
    }

    [Fact]
    public void CheckEdge_Debounce_PreventsRapidFireDetection()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "left")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - First detection
        var result1 = _edgeDetector.CheckEdge(3, 540);
        result1.Should().NotBeNull();

        // Act - Immediate second call (within debounce window, same position)
        var result2 = _edgeDetector.CheckEdge(3, 540);

        // Assert - Should be null due to debounce
        result2.Should().BeNull();

        // Act - Move significantly (beyond 2px) while staying within the 5px edge zone
        var result3 = _edgeDetector.CheckEdge(0, 540);

        // Assert - Should detect again after significant movement
        result3.Should().NotBeNull();
    }

    [Fact]
    public void CheckEdge_NoAdjacentScreen_ReturnsNull()
    {
        // Arrange - screen at edge but no adjacent screen configured
        var layout = _testConfig.Layout;
        // Remove the RightOf reference
        var screenA = layout.Screens.First(s => s.Id == "screen-A");
        screenA.Position = new ScreenPosition(); // No adjacent screens
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act
        var result = _edgeDetector.CheckEdge(1917, 540);

        // Assert
        result.Should().BeNull();
    }

    [Fact]
    public void CheckEdge_PositionOnEdge_ClampedTo0To1()
    {
        // Arrange
        var layout = _testConfig.Layout;
        _layoutManagerMock.Setup(lm => lm.GetAdjacentScreen("screen-A", "left")).Returns(layout.Screens.First(s => s.Id == "screen-B"));
        _layoutManagerMock.Setup(lm => lm.GetLayout()).Returns(layout);
        _edgeDetector.UpdateLayout(layout, "screen-A");

        // Act - cursor slightly above top edge (negative position)
        var result1 = _edgeDetector.CheckEdge(3, -10);
        // Act - cursor slightly below bottom edge (position > 1)
        var result2 = _edgeDetector.CheckEdge(3, 1090);

        // Assert - positions should be clamped
        result1.Should().NotBeNull();
        result1!.PositionOnEdge.Should().BeInRange(0.0, 1.0);
        result2.Should().NotBeNull();
        result2!.PositionOnEdge.Should().BeInRange(0.0, 1.0);
    }

    private ScreenLayout Create3x3GridLayout()
    {
        var screens = new List<Screen>();
        var screenNames = new[,]
        {
            { "screen-top-left", "screen-top", "screen-top-right" },
            { "screen-left", "screen-center", "screen-right" },
            { "screen-bottom-left", "screen-bottom", "screen-bottom-right" }
        };

        for (int row = 0; row < 3; row++)
        {
            for (int col = 0; col < 3; col++)
            {
                var id = screenNames[row, col];
                var x = col * 1920;
                var y = row * 1920 - 1920; // Center at (1920, 0)

                var position = new ScreenPosition();
                if (col > 0) position.LeftOf = screenNames[row, col - 1];
                if (col < 2) position.RightOf = screenNames[row, col + 1];
                if (row > 0) position.Above = screenNames[row - 1, col];
                if (row < 2) position.Below = screenNames[row + 1, col];

                screens.Add(new Screen
                {
                    Id = id,
                    ComputerId = col == 1 ? "computer-A" : "computer-B",
                    Name = id,
                    Bounds = new RectInt32 { X = x, Y = y, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = position,
                    DpiScale = 1.0,
                    IsPrimary = (row == 1 && col == 1)
                });
            }
        }

        return new ScreenLayout
        {
            Screens = screens,
            CurrentScreenId = "screen-center",
            Version = 1
        };
    }
}
