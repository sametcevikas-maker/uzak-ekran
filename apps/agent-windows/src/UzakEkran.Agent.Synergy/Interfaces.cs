namespace UzakEkran.Agent.Synergy;

/// <summary>The connections to the other computers on the desk.</summary>
public interface IKvmLinks
{
    /// <summary>Raised when a computer can be talked to.</summary>
    event Action<string>? Opened;
    /// <summary>Raised when it no longer can.</summary>
    event Action<string>? Closed;
    /// <summary>Raised when nothing came from a computer for a while. What is sent to it may still arrive.</summary>
    event Action<string>? Silent;
    /// <summary>Raised when a silent one is heard again. Its events come after this, none is missing.</summary>
    event Action<string>? Heard;
    /// <summary>Raised for an event that a computer sent.</summary>
    event Action<string, KvmEvent>? Received;
    /// <summary>Raised when a computer tells where the mouse is.</summary>
    event Action<string, int, int>? Pointed;

    /// <summary>Sends an event; it is dropped when there is no connection. Does not wait.</summary>
    void Send(string id, KvmEvent e);

    /// <summary>Tells a computer where the mouse is. Does not wait.</summary>
    void Point(string id, int x, int y);
}

/// <summary>This computer's own monitors, cursor, mouse and keyboard.</summary>
public interface IKvmComputer
{
    /// <summary>Gives the controller what is done on the mouse and keyboard from now on; null ends that.</summary>
    void Listen(KvmController? controller);

    /// <summary>The monitors, and whether the desktop that is showing takes input.</summary>
    (bool Usable, ScreenMap Screens) Look();

    /// <summary>Where the cursor is.</summary>
    (int X, int Y) Cursor { get; }

    /// <summary>Whether a mouse button is down for Windows.</summary>
    bool ButtonDown { get; }

    /// <summary>Whether this key is down for Windows. One that was kept from it is not.</summary>
    bool KeyDown(ushort virtualKey);

    /// <summary>Hides the cursor, away from the edges.</summary>
    void HideCursor();

    /// <summary>Shows it again, here.</summary>
    void ShowCursor(int x, int y);
}
