using System;
using UzakEkran.Agent.Synergy.Models;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Interface for screen layout management - allows mocking in tests
/// </summary>
public interface IScreenLayoutManager
{
    /// <summary>
    /// Gets the current screen layout
    /// </summary>
    ScreenLayout GetLayout();

    /// <summary>
    /// Loads layout from disk
    /// </summary>
    ScreenLayout LoadLayout();

    /// <summary>
    /// Saves layout to disk
    /// </summary>
    void SaveLayout(ScreenLayout layout);

    /// <summary>
    /// Creates a default layout for the current machine
    /// </summary>
    ScreenLayout CreateDefaultLayout();

    /// <summary>
    /// Adds or updates a screen in the layout
    /// </summary>
    void UpsertScreen(Screen screen);

    /// <summary>
    /// Removes a screen from the layout
    /// </summary>
    void RemoveScreen(string screenId);

    /// <summary>
    /// Sets the current active screen
    /// </summary>
    void SetCurrentScreen(string screenId);

    /// <summary>
    /// Updates screen position relationships
    /// </summary>
    void UpdateScreenPosition(string screenId, ScreenPosition position);

    /// <summary>
    /// Gets the screen at the specified virtual coordinates
    /// </summary>
    Screen? GetScreenAt(int x, int y);

    /// <summary>
    /// Gets the adjacent screen in the specified direction
    /// </summary>
    Screen? GetAdjacentScreen(string screenId, string direction);

    /// <summary>
    /// Validates layout topology (no circular references, all referenced screens exist)
    /// </summary>
    LayoutValidationResult ValidateLayout();
}
