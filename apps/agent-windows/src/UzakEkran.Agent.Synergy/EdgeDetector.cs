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
    private readonly IOptions<SynergyConfig> _options;

    // Read on every check so that a changed configuration applies immediately.
    private SynergyConfig _config => _options.Value;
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
        _options = config;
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

        var threshold = _config.EdgeThreshold;

        // In a corner two edges are within the threshold; take the closest edge
        // that actually has a neighbouring screen.
        Screen? targetScreen = null;
        (bool AtEdge, string? Edge, double Position) edgeResult = default;
        foreach (var candidate in EdgesNear(cursorX, cursorY, currentScreen.Bounds, threshold))
        {
            targetScreen = _layoutManager.GetAdjacentScreen(_currentScreenId, candidate.Edge);
            if (targetScreen != null)
            {
                edgeResult = (true, candidate.Edge, candidate.Position);
                break;
            }
        }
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
    /// Edges of <paramref name="bounds"/> within <paramref name="threshold"/> pixels
    /// of the point, closest first, with the point's relative position (0..1) along each.
    /// </summary>
    private static IEnumerable<(string Edge, double Position)> EdgesNear(int x, int y, RectInt32 bounds, int threshold)
    {
        var vertical = bounds.Height > 0 ? Math.Clamp((double)(y - bounds.Y) / bounds.Height, 0, 1) : 0.5;
        var horizontal = bounds.Width > 0 ? Math.Clamp((double)(x - bounds.X) / bounds.Width, 0, 1) : 0.5;

        var edges = new List<(string Edge, double Position, int Distance)>();
        if (x - bounds.X <= threshold) edges.Add(("left", vertical, x - bounds.X));
        if (bounds.Right - x <= threshold) edges.Add(("right", vertical, bounds.Right - x));
        if (y - bounds.Y <= threshold) edges.Add(("top", horizontal, y - bounds.Y));
        if (bounds.Bottom - y <= threshold) edges.Add(("bottom", horizontal, bounds.Bottom - y));

        return edges.OrderBy(e => e.Distance).Select(e => (e.Edge, e.Position));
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