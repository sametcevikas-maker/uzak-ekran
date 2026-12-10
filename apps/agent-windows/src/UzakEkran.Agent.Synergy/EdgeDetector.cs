using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Synergy.Models;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Detects when cursor reaches screen edges and calculates warp targets
/// </summary>
public sealed class EdgeDetector
{
    private readonly ILogger<EdgeDetector> _logger;
    private readonly SynergyConfig _config;
    private readonly IScreenLayoutManager _layoutManager;

    private ScreenLayout? _currentLayout;
    private string? _currentScreenId;
    private DateTime _lastEdgeDetection = DateTime.MinValue;
    private Point? _lastCursorPosition;

    public EdgeDetector(
        ILogger<EdgeDetector> logger,
        IOptions<SynergyConfig> config,
        IScreenLayoutManager layoutManager)
    {
        _logger = logger;
        _config = config.Value;
        _layoutManager = layoutManager;
    }

    /// <summary>
    /// Updates the current layout and screen
    /// </summary>
    public void UpdateLayout(ScreenLayout layout, string currentScreenId)
    {
        _currentLayout = layout;
        _currentScreenId = currentScreenId;
    }

    /// <summary>
    /// Checks if cursor is near an edge and returns warp target if so
    /// </summary>
    public EdgeDetectionResult? CheckEdge(int cursorX, int cursorY)
    {
        if (!_config.Enabled || !_config.WarpEnabled)
            return null;

        if (_currentLayout == null || string.IsNullOrEmpty(_currentScreenId))
            return null;

        // Debounce check
        var now = DateTime.UtcNow;
        if ((now - _lastEdgeDetection).TotalMilliseconds < _config.DebounceMs)
        {
            // Return cached result if position hasn't changed significantly
            if (_lastCursorPosition.HasValue &&
                Math.Abs(cursorX - _lastCursorPosition.Value.X) < 2 &&
                Math.Abs(cursorY - _lastCursorPosition.Value.Y) < 2)
            {
                return null;
            }
        }

        var currentScreen = _currentLayout.Screens.FirstOrDefault(s => s.Id == _currentScreenId);
        if (currentScreen == null)
            return null;

        var bounds = currentScreen.Bounds;
        var threshold = _config.EdgeThreshold;

        // Check if cursor is near any edge
        var edgeResult = IsNearEdge(cursorX, cursorY, currentScreen.Bounds, threshold);
        if (!edgeResult.AtEdge || string.IsNullOrEmpty(edgeResult.Edge))
            return null;

        // Find adjacent screen in that direction
        var targetScreen = _layoutManager.GetAdjacentScreen(_currentScreenId, edgeResult.Edge!);
        if (targetScreen == null)
            return null;

        // Calculate target position on adjacent screen
        var targetBounds = targetScreen.Bounds;
        var oppositeEdge = GetOppositeEdge(edgeResult.Edge!);
        var warpPosition = CalculateWarpPosition(edgeResult.Edge!, edgeResult.Position, targetScreen.Bounds, oppositeEdge);

        _lastEdgeDetection = DateTime.UtcNow;
        _lastCursorPosition = new Point(cursorX, cursorY);

        var result = new EdgeDetectionResult
        {
            AtEdge = true,
            Edge = edgeResult.Edge,
            TargetScreenId = targetScreen.Id,
            PositionOnEdge = edgeResult.Position,
            TargetPosition = new Models.WarpPosition
            {
                X = warpPosition.X,
                Y = warpPosition.Y
            }
        };

        _logger.LogDebug("Edge detected: {Edge} on screen {ScreenId}, warping to {TargetScreen} at ({X},{Y})",
            edgeResult.Edge, _currentScreenId, targetScreen.Id, warpPosition.X, warpPosition.Y);

        return result;
    }

    /// <summary>
    /// Checks if point is within edge threshold
    /// </summary>
    private (bool AtEdge, string? Edge, double Position) IsNearEdge(int x, int y, RectInt32 bounds, int threshold)
    {
        // Check left edge
        if (x - bounds.X <= threshold)
        {
            var position = bounds.Height > 0 ? (double)(y - bounds.Y) / bounds.Height : 0.5;
            return (true, "left", Math.Clamp(position, 0, 1));
        }

        // Check right edge
        if (bounds.Right - x <= threshold)
        {
            var position = bounds.Height > 0 ? (double)(y - bounds.Y) / bounds.Height : 0.5;
            return (true, "right", Math.Clamp(position, 0, 1));
        }

        // Check top edge
        if (y - bounds.Y <= threshold)
        {
            var position = bounds.Width > 0 ? (double)(x - bounds.X) / bounds.Width : 0.5;
            return (true, "top", Math.Clamp(position, 0, 1));
        }

        // Check bottom edge
        if (bounds.Bottom - y <= threshold)
        {
            var position = bounds.Width > 0 ? (double)(x - bounds.X) / bounds.Width : 0.5;
            return (true, "bottom", Math.Clamp(position, 0, 1));
        }

        return (false, null, 0);
    }

    /// <summary>
    /// Calculates target position on adjacent screen based on proportional mapping
    /// </summary>
    private Point CalculateWarpPosition(
        string sourceEdge,
        double sourcePosition,
        RectInt32 targetBounds,
        string targetEdge)
    {
        var clampedPosition = Math.Clamp(sourcePosition, 0.0, 1.0);

        return targetEdge switch
        {
            "left" => new Point(
                targetBounds.X,
                targetBounds.Y + (int)Math.Round(clampedPosition * targetBounds.Height)
            ),
            "right" => new Point(
                targetBounds.Right,
                targetBounds.Y + (int)Math.Round(clampedPosition * targetBounds.Height)
            ),
            "top" => new Point(
                targetBounds.X + (int)Math.Round(clampedPosition * targetBounds.Width),
                targetBounds.Y
            ),
            "bottom" => new Point(
                targetBounds.X + (int)Math.Round(clampedPosition * targetBounds.Width),
                targetBounds.Bottom
            ),
            _ => new Point(targetBounds.X, targetBounds.Y)
        };
    }

    /// <summary>
    /// Gets the opposite edge
    /// </summary>
    private static string GetOppositeEdge(string edge)
    {
        return edge switch
        {
            "left" => "right",
            "right" => "left",
            "top" => "bottom",
            "bottom" => "top",
            _ => "right"
        };
    }

    /// <summary>
    /// Forces a layout update (call when layout changes)
    /// </summary>
    public void RefreshLayout()
    {
        _currentLayout = _layoutManager.GetLayout();
    }
}