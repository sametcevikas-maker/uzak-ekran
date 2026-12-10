using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.Core.Models;
using UzakEkran.Agent.Synergy.Models;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Manages screen layout persistence and validation
/// </summary>
public sealed class ScreenLayoutManager : IScreenLayoutManager
{
    private readonly ILogger<ScreenLayoutManager> _logger;
    private readonly SynergyConfig _config;
    private readonly string _layoutFilePath;

    private ScreenLayout? _cachedLayout;

    /// <summary>
    /// Creates the manager. The layout is stored in
    /// %ProgramData%\UzakEkran\Synergy\layout.json unless <paramref name="layoutFilePath"/> is given.
    /// </summary>
    public ScreenLayoutManager(
        ILogger<ScreenLayoutManager> logger,
        IOptions<SynergyConfig> config,
        string? layoutFilePath = null)
    {
        _logger = logger;
        _config = config.Value;

        if (string.IsNullOrEmpty(layoutFilePath))
        {
            var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            layoutFilePath = Path.Combine(appDataPath, "UzakEkran", "Synergy", "layout.json");
        }
        _layoutFilePath = layoutFilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(_layoutFilePath)!);
    }

    /// <summary>
    /// Gets the current screen layout
    /// </summary>
    public ScreenLayout GetLayout()
    {
        if (_cachedLayout != null)
            return _cachedLayout;

        return LoadLayout();
    }

    /// <summary>
    /// Loads layout from disk
    /// </summary>
    public ScreenLayout LoadLayout()
    {
        try
        {
            if (File.Exists(_layoutFilePath))
            {
                var json = File.ReadAllText(_layoutFilePath);
                var layout = JsonSerializer.Deserialize<ScreenLayout>(json, UzakEkran.Agent.Core.JsonOptions.Default);
                if (layout != null)
                {
                    _cachedLayout = layout;
                    _logger.LogInformation("Loaded Synergy layout with {Count} screens", layout.Screens.Count);
                    return layout;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load Synergy layout from {Path}", _layoutFilePath);
        }

        // Return default layout if load failed
        return CreateDefaultLayout();
    }

    /// <summary>
    /// Saves layout to disk
    /// </summary>
    /// <remarks>
    /// The stored copy gets a version one higher than both the given layout and
    /// the last saved one; the caller's object is not modified.
    /// </remarks>
    public void SaveLayout(ScreenLayout layout)
    {
        try
        {
            var json = JsonSerializer.Serialize(layout, UzakEkran.Agent.Core.JsonOptions.Default);
            var stored = JsonSerializer.Deserialize<ScreenLayout>(json, UzakEkran.Agent.Core.JsonOptions.Default)!;
            stored.Version = Math.Max(layout.Version, _cachedLayout?.Version ?? 0) + 1;
            json = JsonSerializer.Serialize(stored, UzakEkran.Agent.Core.JsonOptions.Default);
            File.WriteAllText(_layoutFilePath, json);
            _cachedLayout = stored;
            _logger.LogInformation("Saved Synergy layout v{Version} with {Count} screens", stored.Version, stored.Screens.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save Synergy layout to {Path}", _layoutFilePath);
        }
    }

    /// <summary>
    /// Creates a default layout for the current machine
    /// </summary>
    /// <remarks>Uses the layout from configuration (Agent:Synergy:Layout) when it lists screens.</remarks>
    public ScreenLayout CreateDefaultLayout()
    {
        if (_config.Layout?.Screens.Count > 0)
        {
            var json = JsonSerializer.Serialize(_config.Layout, UzakEkran.Agent.Core.JsonOptions.Default);
            var configured = JsonSerializer.Deserialize<ScreenLayout>(json, UzakEkran.Agent.Core.JsonOptions.Default)!;
            _cachedLayout = configured;
            return configured;
        }

        var computerId = Environment.MachineName;
        var layout = SynergyDefaults.CreateDefaultLayout(computerId);
        _cachedLayout = layout;
        return layout;
    }

    /// <summary>
    /// Adds or updates a screen in the layout
    /// </summary>
    public void UpsertScreen(Screen screen)
    {
        var layout = GetLayout();
        var existingIndex = layout.Screens.FindIndex(s => s.Id == screen.Id);
        if (existingIndex >= 0)
        {
            layout.Screens[existingIndex] = screen;
        }
        else
        {
            layout.Screens.Add(screen);
        }
        SaveLayout(layout);
    }

    /// <summary>
    /// Removes a screen from the layout
    /// </summary>
    public void RemoveScreen(string screenId)
    {
        var layout = GetLayout();
        layout.Screens.RemoveAll(s => s.Id == screenId);

        // Drop links that pointed at the removed screen.
        foreach (var screen in layout.Screens)
        {
            var pos = screen.Position;
            if (pos.LeftOf == screenId) pos.LeftOf = null;
            if (pos.RightOf == screenId) pos.RightOf = null;
            if (pos.Above == screenId) pos.Above = null;
            if (pos.Below == screenId) pos.Below = null;
        }

        if (layout.CurrentScreenId == screenId)
        {
            layout.CurrentScreenId = layout.Screens.FirstOrDefault()?.Id ?? string.Empty;
        }
        SaveLayout(layout);
    }

    /// <summary>
    /// Sets the current active screen
    /// </summary>
    public void SetCurrentScreen(string screenId)
    {
        var layout = GetLayout();
        if (layout.Screens.Any(s => s.Id == screenId))
        {
            layout.CurrentScreenId = screenId;
            SaveLayout(layout);
        }
    }

    /// <summary>
    /// Updates screen position relationships
    /// </summary>
    public void UpdateScreenPosition(string screenId, ScreenPosition position)
    {
        var layout = GetLayout();
        var screen = layout.Screens.FirstOrDefault(s => s.Id == screenId);
        if (screen != null)
        {
            screen.Position = position;
            SaveLayout(layout);
        }
    }

    /// <summary>
    /// Gets the screen at the specified virtual coordinates
    /// </summary>
    public Screen? GetScreenAt(int x, int y)
    {
        var layout = GetLayout();
        return layout.Screens.FirstOrDefault(s =>
            x >= s.Bounds.X && x < s.Bounds.Right &&
            y >= s.Bounds.Y && y < s.Bounds.Bottom);
    }

    /// <summary>
    /// Gets the adjacent screen in the specified direction
    /// </summary>
    public Screen? GetAdjacentScreen(string screenId, string direction)
    {
        var layout = GetLayout();
        var screen = layout.Screens.FirstOrDefault(s => s.Id == screenId);
        if (screen == null) return null;

        var targetId = direction.ToLowerInvariant() switch
        {
            "left" => screen.Position.LeftOf,
            "right" => screen.Position.RightOf,
            "top" or "above" => screen.Position.Above,
            "bottom" or "below" => screen.Position.Below,
            _ => null
        };

        if (string.IsNullOrEmpty(targetId)) return null;

        return layout.Screens.FirstOrDefault(s => s.Id == targetId);
    }

    /// <summary>
    /// Validates layout topology (no circular references, all referenced screens exist)
    /// </summary>
    public LayoutValidationResult ValidateLayout()
    {
        var layout = GetLayout();
        var errors = new List<string>();
        var warnings = new List<string>();

        var screenIds = layout.Screens.Select(s => s.Id).ToHashSet();

        // Check for missing references
        foreach (var screen in layout.Screens)
        {
            var pos = screen.Position;
            var references = new[] { pos.LeftOf, pos.RightOf, pos.Above, pos.Below }
                .Where(r => !string.IsNullOrEmpty(r))
                .ToList();

            foreach (var refId in references)
            {
                if (!screenIds.Contains(refId!))
                {
                    errors.Add($"Screen '{screen.Id}' references non-existent screen '{refId}'");
                }
            }

        }

        // Following one direction must never come back to where it started
        // (A right-of B right-of C right-of A, or a screen linked to itself).
        // A pair of opposite links (A.LeftOf = B, B.RightOf = A) is normal.
        var byId = layout.Screens.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => g.First());
        var directions = new Func<ScreenPosition, string?>[] { p => p.LeftOf, p => p.RightOf, p => p.Above, p => p.Below };
        var reported = new HashSet<string>();
        foreach (var screen in layout.Screens)
        {
            foreach (var next in directions)
            {
                if (HasCycle(screen.Id, byId, next) && reported.Add(screen.Id))
                {
                    errors.Add($"Circular reference detected involving screen '{screen.Id}'");
                }
            }
        }

        // Check for duplicate IDs
        var duplicates = layout.Screens
            .GroupBy(s => s.Id)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        foreach (var dup in duplicates)
        {
            errors.Add($"Duplicate screen ID: '{dup}'");
        }

        // Check current screen exists
        if (!string.IsNullOrEmpty(layout.CurrentScreenId) &&
            !screenIds.Contains(layout.CurrentScreenId))
        {
            warnings.Add($"Current screen ID '{layout.CurrentScreenId}' not found in layout");
        }

        return new LayoutValidationResult
        {
            IsValid = errors.Count == 0,
            Errors = errors,
            Warnings = warnings
        };
    }

    private static bool HasCycle(string startId, Dictionary<string, Screen> byId, Func<ScreenPosition, string?> next)
    {
        var visited = new HashSet<string> { startId };
        var current = startId;
        while (byId.TryGetValue(current, out var screen))
        {
            var target = next(screen.Position);
            if (string.IsNullOrEmpty(target)) return false;
            if (target == startId) return true;
            if (!visited.Add(target)) return false; // a loop that does not include startId
            current = target;
        }
        return false;
    }
}

/// <summary>
/// Layout validation result
/// </summary>
public class LayoutValidationResult
{
    public bool IsValid { get; set; }
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}