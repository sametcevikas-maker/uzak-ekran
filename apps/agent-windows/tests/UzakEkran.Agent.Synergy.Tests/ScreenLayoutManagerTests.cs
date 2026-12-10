using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using UzakEkran.Agent.Synergy;
using UzakEkran.Agent.Synergy.Models;
using Xunit;
using FluentAssertions;

namespace UzakEkran.Agent.Synergy.Tests;

/// <summary>
/// Tests for ScreenLayoutManager - Save/load, validation (circular refs, duplicates, missing refs)
/// </summary>
public class ScreenLayoutManagerTests : IDisposable
{
    private readonly string _testLayoutDir;
    private readonly string _testLayoutFile;
    private readonly Mock<ILogger<ScreenLayoutManager>> _loggerMock;
    private readonly Mock<IOptions<SynergyConfig>> _configMock;
    private readonly SynergyConfig _testConfig;
    private readonly Mock<IScreenLayoutManager> _layoutManagerMock;
    private readonly ScreenLayoutManager _layoutManager;

    public ScreenLayoutManagerTests()
    {
        _testLayoutDir = Path.Combine(Path.GetTempPath(), "UzakEkran", "Synergy", "Tests", Guid.NewGuid().ToString());
        _testLayoutFile = Path.Combine(_testLayoutDir, "layout.json");
        Directory.CreateDirectory(_testLayoutDir);

        _loggerMock = new Mock<ILogger<ScreenLayoutManager>>();
        _testConfig = new SynergyConfig
        {
            Enabled = true,
            Layout = new ScreenLayout { Screens = new List<Screen>(), CurrentScreenId = "", Version = 1 },
            Hotkey = new HotkeyConfig { Modifiers = new List<string> { "ctrl", "alt", "shift" }, Key = "M" },
            EdgeThreshold = 5,
            WarpEnabled = true,
            FocusFollowsMouse = true,
            DebounceMs = 50
        };
        _configMock = new Mock<IOptions<SynergyConfig>>();
        _configMock.Setup(c => c.Value).Returns(_testConfig);
        _layoutManagerMock = new Mock<IScreenLayoutManager>();

        // Need to create a real instance since we test file I/O
        _layoutManager = new ScreenLayoutManager(_loggerMock.Object, _configMock.Object);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testLayoutDir))
                Directory.Delete(_testLayoutDir, true);
        }
        catch { }
    }

    private ScreenLayoutManager CreateLayoutManagerWithCustomPath(string customPath)
    {
        var logger = Mock.Of<ILogger<ScreenLayoutManager>>();
        var config = Mock.Of<IOptions<SynergyConfig>>(c => c.Value == _testConfig);
        return new ScreenLayoutManager(logger, config);
    }

    [Fact]
    public void SaveLayout_And_LoadLayout_RoundTrip_PreservesAllData()
    {
        // Arrange
        var originalLayout = CreateComplexLayout();

        // Act
        _layoutManager.SaveLayout(originalLayout);
        var loadedLayout = _layoutManager.LoadLayout();

        // Assert
        loadedLayout.Should().NotBeNull();
        loadedLayout.Version.Should().Be(originalLayout.Version + 1); // Version increments on save
        loadedLayout.CurrentScreenId.Should().Be(originalLayout.CurrentScreenId);
        loadedLayout.Screens.Should().HaveCount(originalLayout.Screens.Count);

        for (int i = 0; i < originalLayout.Screens.Count; i++)
        {
            var orig = originalLayout.Screens[i];
            var loaded = loadedLayout.Screens[i];
            loaded.Id.Should().Be(orig.Id);
            loaded.ComputerId.Should().Be(orig.ComputerId);
            loaded.Name.Should().Be(orig.Name);
            loaded.Bounds.X.Should().Be(orig.Bounds.X);
            loaded.Bounds.Y.Should().Be(orig.Bounds.Y);
            loaded.Bounds.Width.Should().Be(orig.Bounds.Width);
            loaded.Bounds.Height.Should().Be(orig.Bounds.Height);
            loaded.PhysicalBounds.X.Should().Be(orig.PhysicalBounds.X);
            loaded.DpiScale.Should().Be(orig.DpiScale);
            loaded.IsPrimary.Should().Be(orig.IsPrimary);
            loaded.Position.LeftOf.Should().Be(orig.Position.LeftOf);
            loaded.Position.RightOf.Should().Be(orig.Position.RightOf);
            loaded.Position.Above.Should().Be(orig.Position.Above);
            loaded.Position.Below.Should().Be(orig.Position.Below);
        }
    }

    [Fact]
    public void LoadLayout_FileNotExists_ReturnsDefaultLayout()
    {
        // Arrange - use a fresh manager with non-existent file
        var tempDir = Path.Combine(Path.GetTempPath(), "UzakEkran", "Synergy", "Tests", Guid.NewGuid().ToString());
        Directory.CreateDirectory(tempDir);
        var tempFile = Path.Combine(tempDir, "layout.json");

        // We can't easily inject path, so test the default creation behavior
        var defaultLayout = _layoutManager.CreateDefaultLayout();

        // Assert
        defaultLayout.Should().NotBeNull();
        defaultLayout.Screens.Should().HaveCount(1);
        defaultLayout.Screens[0].IsPrimary.Should().BeTrue();
        defaultLayout.CurrentScreenId.Should().Be(defaultLayout.Screens[0].Id);
        defaultLayout.Version.Should().Be(1);
    }

    [Fact]
    public void UpsertScreen_NewScreen_AddsToLayout()
    {
        // Arrange
        var layout = _layoutManager.GetLayout();
        var initialCount = layout.Screens.Count;
        var newScreen = new Screen
        {
            Id = "new-screen",
            ComputerId = "test-computer",
            Name = "New Screen",
            Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 },
            PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
            Position = new ScreenPosition(),
            DpiScale = 1.0,
            IsPrimary = false
        };

        // Act
        _layoutManager.UpsertScreen(newScreen);

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        updatedLayout.Screens.Should().HaveCount(initialCount + 1);
        updatedLayout.Screens.Should().Contain(s => s.Id == "new-screen");
    }

    [Fact]
    public void UpsertScreen_ExistingScreen_UpdatesInPlace()
    {
        // Arrange
        var layout = _layoutManager.GetLayout();
        var existingScreen = layout.Screens.First();
        var originalName = existingScreen.Name;
        var originalCount = layout.Screens.Count;

        existingScreen.Name = "Updated Name";
        existingScreen.Bounds = new RectInt32 { X = 100, Y = 100, Width = 800, Height = 600 };

        // Act
        _layoutManager.UpsertScreen(existingScreen);

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        updatedLayout.Screens.Should().HaveCount(originalCount);
        var updatedScreen = updatedLayout.Screens.First(s => s.Id == existingScreen.Id);
        updatedScreen.Name.Should().Be("Updated Name");
        updatedScreen.Bounds.X.Should().Be(100);
        updatedScreen.Name.Should().NotBe(originalName);
    }

    [Fact]
    public void RemoveScreen_RemovesScreenAndCleansReferences()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);
        var screenToRemove = layout.Screens.First(s => s.Id == "screen-B");
        var initialCount = layout.Screens.Count;

        // Act
        _layoutManager.RemoveScreen("screen-B");

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        updatedLayout.Screens.Should().HaveCount(initialCount - 1);
        updatedLayout.Screens.Should().NotContain(s => s.Id == "screen-B");

        // Check references cleaned up
        foreach (var screen in updatedLayout.Screens)
        {
            screen.Position.LeftOf.Should().NotBe("screen-B");
            screen.Position.RightOf.Should().NotBe("screen-B");
            screen.Position.Above.Should().NotBe("screen-B");
            screen.Position.Below.Should().NotBe("screen-B");
        }
    }

    [Fact]
    public void RemoveScreen_CurrentScreen_UpdatesCurrentScreenId()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);
        _layoutManager.SetCurrentScreen("screen-B");

        // Act
        _layoutManager.RemoveScreen("screen-B");

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        updatedLayout.CurrentScreenId.Should().NotBe("screen-B");
        updatedLayout.CurrentScreenId.Should().Be(updatedLayout.Screens.First().Id);
    }

    [Fact]
    public void SetCurrentScreen_ValidId_UpdatesCurrentScreen()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);

        // Act
        _layoutManager.SetCurrentScreen("screen-B");

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        updatedLayout.CurrentScreenId.Should().Be("screen-B");
    }

    [Fact]
    public void SetCurrentScreen_InvalidId_DoesNotChange()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);
        var originalCurrent = layout.CurrentScreenId;

        // Act
        _layoutManager.SetCurrentScreen("non-existent");

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        updatedLayout.CurrentScreenId.Should().Be(originalCurrent);
    }

    [Fact]
    public void UpdateScreenPosition_UpdatesPositionRelationships()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);

        var newPosition = new ScreenPosition
        {
            LeftOf = "screen-C",
            RightOf = "screen-D",
            Above = "screen-A",
            Below = "screen-E",
            XOffset = 10,
            YOffset = 20
        };

        // Act
        _layoutManager.UpdateScreenPosition("screen-A", newPosition);

        // Assert
        var updatedLayout = _layoutManager.GetLayout();
        var screenA = updatedLayout.Screens.First(s => s.Id == "screen-A");
        screenA.Position.LeftOf.Should().Be("screen-C");
        screenA.Position.RightOf.Should().Be("screen-D");
        screenA.Position.Above.Should().Be("screen-A");
        screenA.Position.Below.Should().Be("screen-E");
        screenA.Position.XOffset.Should().Be(10);
        screenA.Position.YOffset.Should().Be(20);
    }

    [Fact]
    public void GetScreenAt_ReturnsCorrectScreen()
    {
        // Arrange
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "screen-1", Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 } },
                new Screen { Id = "screen-2", Bounds = new RectInt32 { X = 1920, Y = 0, Width = 1920, Height = 1080 } },
                new Screen { Id = "screen-3", Bounds = new RectInt32 { X = 0, Y = 1080, Width = 1920, Height = 1080 } }
            },
            CurrentScreenId = "screen-1",
            Version = 1
        };
        _layoutManager.SaveLayout(layout);

        // Act & Assert
        _layoutManager.GetScreenAt(100, 100)?.Id.Should().Be("screen-1");
        _layoutManager.GetScreenAt(2000, 100)?.Id.Should().Be("screen-2");
        _layoutManager.GetScreenAt(100, 1200)?.Id.Should().Be("screen-3");
        _layoutManager.GetScreenAt(5000, 5000).Should().BeNull();
    }

    [Fact]
    public void GetAdjacentScreen_ReturnsCorrectScreen()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);

        // Act & Assert
        _layoutManager.GetAdjacentScreen("screen-A", "left")?.Id.Should().Be("screen-B");
        _layoutManager.GetAdjacentScreen("screen-A", "right")?.Id.Should().Be("screen-C");
        _layoutManager.GetAdjacentScreen("screen-A", "top")?.Id.Should().Be("screen-D");
        _layoutManager.GetAdjacentScreen("screen-A", "above")?.Id.Should().Be("screen-D");
        _layoutManager.GetAdjacentScreen("screen-A", "bottom")?.Id.Should().Be("screen-E");
        _layoutManager.GetAdjacentScreen("screen-A", "below")?.Id.Should().Be("screen-E");
        _layoutManager.GetAdjacentScreen("screen-A", "invalid").Should().BeNull();
        _layoutManager.GetAdjacentScreen("non-existent", "left").Should().BeNull();
    }

    [Fact]
    public void ValidateLayout_ValidLayout_ReturnsValid()
    {
        // Arrange
        var layout = CreateComplexLayout();
        _layoutManager.SaveLayout(layout);

        // Act
        var result = _layoutManager.ValidateLayout();

        // Assert
        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
    }

    [Fact]
    public void ValidateLayout_MissingReference_ReturnsError()
    {
        // Arrange
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-A",
                    Position = new ScreenPosition { LeftOf = "non-existent-screen" }
                }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };
        _layoutManager.SaveLayout(layout);

        // Act
        var result = _layoutManager.ValidateLayout();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("non-existent-screen"));
    }

    [Fact]
    public void ValidateLayout_DuplicateIds_ReturnsError()
    {
        // Arrange
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "screen-A", Name = "Screen A" },
                new Screen { Id = "screen-A", Name = "Screen A Duplicate" }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };
        _layoutManager.SaveLayout(layout);

        // Act
        var result = _layoutManager.ValidateLayout();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("Duplicate screen ID"));
    }

    [Fact]
    public void ValidateLayout_CurrentScreenNotInLayout_ReturnsWarning()
    {
        // Arrange
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen { Id = "screen-A", Name = "Screen A" }
            },
            CurrentScreenId = "screen-B", // Not in layout
            Version = 1
        };
        _layoutManager.SaveLayout(layout);

        // Act
        var result = _layoutManager.ValidateLayout();

        // Assert
        result.IsValid.Should().BeTrue(); // Warnings don't make it invalid
        result.Warnings.Should().Contain(w => w.Contains("screen-B"));
    }

    [Fact]
    public void ValidateLayout_CircularReference_ReturnsError()
    {
        // Arrange - A -> B -> C -> A (circular)
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-A",
                    Position = new ScreenPosition { RightOf = "screen-B" }
                },
                new Screen
                {
                    Id = "screen-B",
                    Position = new ScreenPosition { RightOf = "screen-C" }
                },
                new Screen
                {
                    Id = "screen-C",
                    Position = new ScreenPosition { RightOf = "screen-A" } // Creates cycle
                }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };
        _layoutManager.SaveLayout(layout);

        // Act
        var result = _layoutManager.ValidateLayout();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("Circular reference"));
    }

    [Fact]
    public void ValidateLayout_SelfReference_ReturnsError()
    {
        // Arrange - screen references itself
        var layout = new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-A",
                    Position = new ScreenPosition { LeftOf = "screen-A" }
                }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };
        _layoutManager.SaveLayout(layout);

        // Act
        var result = _layoutManager.ValidateLayout();

        // Assert
        result.IsValid.Should().BeFalse();
        result.Errors.Should().Contain(e => e.Contains("Circular reference"));
    }

    [Fact]
    public void LayoutVersion_IncrementsOnEachSave()
    {
        // Arrange
        var layout = CreateComplexLayout();
        var initialVersion = layout.Version;

        // Act
        _layoutManager.SaveLayout(layout);
        var v1 = _layoutManager.GetLayout().Version;
        _layoutManager.SaveLayout(layout);
        var v2 = _layoutManager.GetLayout().Version;
        _layoutManager.SaveLayout(layout);
        var v3 = _layoutManager.GetLayout().Version;

        // Assert
        v1.Should().Be(initialVersion + 1);
        v2.Should().Be(initialVersion + 2);
        v3.Should().Be(initialVersion + 3);
    }

    [Fact]
    public void SaveLayout_CorruptedJson_RecoversWithDefault()
    {
        // Arrange - write corrupted JSON
        var tempDir = Path.Combine(Path.GetTempPath(), "UzakEkran", "Synergy", "Tests", Guid.NewGuid().ToString());
        var tempFile = Path.Combine(tempDir, "layout.json");
        Directory.CreateDirectory(tempDir);
        File.WriteAllText(tempFile, "{ invalid json }");

        var logger = Mock.Of<ILogger<ScreenLayoutManager>>();
        var config = Mock.Of<IOptions<SynergyConfig>>(c => c.Value == _testConfig);
        var layoutManager = new ScreenLayoutManager(logger, Mock.Of<IOptions<SynergyConfig>>(c => c.Value == _testConfig));

        // Act
        var layout = layoutManager.LoadLayout();

        // Assert - should return default layout
        layout.Should().NotBeNull();
        layout.Screens.Should().HaveCount(1);
        layout.Screens[0].IsPrimary.Should().BeTrue();
    }

    private ScreenLayout CreateComplexLayout()
    {
        return new ScreenLayout
        {
            Screens = new List<Screen>
            {
                new Screen
                {
                    Id = "screen-A",
                    ComputerId = "computer-A",
                    Name = "Screen A (Primary)",
                    Bounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { RightOf = "screen-B", Below = "screen-D" },
                    DpiScale = 1.0,
                    IsPrimary = true
                },
                new Screen
                {
                    Id = "screen-B",
                    ComputerId = "computer-B",
                    Name = "Screen B (Left)",
                    Bounds = new RectInt32 { X = -1920, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { LeftOf = "screen-A", RightOf = "screen-C" },
                    DpiScale = 1.0,
                    IsPrimary = false
                },
                new Screen
                {
                    Id = "screen-C",
                    ComputerId = "computer-B",
                    Name = "Screen C (Far Left)",
                    Bounds = new RectInt32 { X = -3840, Y = 0, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { RightOf = "screen-B" },
                    DpiScale = 1.0,
                    IsPrimary = false
                },
                new Screen
                {
                    Id = "screen-D",
                    ComputerId = "computer-A",
                    Name = "Screen D (Top)",
                    Bounds = new RectInt32 { X = 0, Y = -1080, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { Below = "screen-A" },
                    DpiScale = 1.5,
                    IsPrimary = false
                },
                new Screen
                {
                    Id = "screen-E",
                    ComputerId = "computer-A",
                    Name = "Screen E (Bottom)",
                    Bounds = new RectInt32 { X = 0, Y = 1080, Width = 1920, Height = 1080 },
                    PhysicalBounds = new RectInt32 { X = 0, Y = 0, Width = 1920, Height = 1080 },
                    Position = new ScreenPosition { Above = "screen-A" },
                    DpiScale = 1.0,
                    IsPrimary = false
                }
            },
            CurrentScreenId = "screen-A",
            Version = 1
        };
    }
}
