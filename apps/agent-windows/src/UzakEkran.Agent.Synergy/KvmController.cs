using Microsoft.Extensions.Logging;
using UzakEkran.Agent.Core.Abstractions;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Moves this computer's mouse and keyboard over the edge of the screen to the computer
/// beside it, and lets the mouse of another one in (docs/adr/021). The computer that the
/// mouse is plugged into decides everything; the other one only does what it is told.
/// <para>
/// The mouse and key methods take what a person does on this computer's own devices, never
/// injected input, and answer whether Windows here must not see it.
/// </para>
/// </summary>
public sealed class KvmController
{
    /// <summary>How far the mouse must push on past the edge to cross it.</summary>
    public const int PushPixels = 12;

    private const ushort VkShift = 0xA0, VkRightShift = 0xA1, VkCtrl = 0xA2, VkRightCtrl = 0xA3, VkAlt = 0xA4, VkRightAlt = 0xA5, VkM = 0x4D;

    /// <summary>Held while crossing, these go along: a Ctrl+click may have begun here.</summary>
    private static readonly KeyEvent[] Carried =
    [
        new(VkShift, 0x2A, false, true),
        new(VkRightShift, 0x36, false, true),
        new(VkCtrl, 0x1D, false, true),
        new(VkRightCtrl, 0x1D, true, true),
    ];

    private readonly IKvmComputer _computer;
    private readonly IInputInjection _input;
    private readonly IKvmLinks _links;
    private readonly ILogger<KvmController> _logger;
    private readonly object _lock = new();

    private KvmDesk _desk = KvmDesk.Empty;
    private bool _usable;
    private bool _paused;
    private ScreenMap _screens = ScreenMap.Empty;
    private readonly Dictionary<string, StatusEvent> _peers = [];
    private readonly HashSet<string> _silent = [];

    // This computer's mouse on another one.
    private string? _remote;
    private (int X, int Y) _at;
    private (int X, int Y) _leftAt;
    private Side _pushSide;
    private int _push;
    private readonly Dictionary<int, KeyEvent> _remoteKeys = [];
    private readonly HashSet<MouseButton> _remoteButtons = [];
    // Pressed there and still held after the mouse came back: Windows here never saw the
    // press, so it does not see the repeats and the release either.
    private readonly HashSet<int> _orphanKeys = [];
    private readonly HashSet<MouseButton> _orphanButtons = [];

    // Another computer's mouse on this one.
    private string? _controlledBy;
    private readonly Dictionary<int, KeyEvent> _injectedKeys = [];
    private readonly HashSet<MouseButton> _injectedButtons = [];

    /// <summary>A controller that listens to <paramref name="links"/>.</summary>
    public KvmController(IKvmComputer computer, IInputInjection input, IKvmLinks links, ILogger<KvmController> logger)
    {
        _computer = computer;
        _input = input;
        _links = links;
        _logger = logger;
        links.Opened += OnOpened;
        links.Closed += OnClosed;
        links.Silent += OnSilent;
        links.Heard += OnHeard;
        links.Received += OnReceived;
        links.Pointed += OnPointed;
    }

    /// <summary>Raised when <see cref="Paused"/> changed.</summary>
    public event Action? PausedChanged;

    /// <summary>The person at this computer stopped the crossing with Ctrl+Alt+Shift+M.</summary>
    public bool Paused { get { lock (_lock) return _paused; } }

    /// <summary>The computer that this one's mouse is on, or null.</summary>
    public string? Remote { get { lock (_lock) return _remote; } }

    /// <summary>Sets which computers are beside which.</summary>
    public void SetDesk(KvmDesk desk)
    {
        lock (_lock) _desk = desk;
    }

    /// <summary>
    /// Sets this computer's monitors, and whether its desktop takes input: it does not while
    /// it is locked or asks for an administrator.
    /// </summary>
    public void SetComputer(bool usable, ScreenMap screens)
    {
        lock (_lock)
        {
            if (usable == _usable && screens.Equals(_screens)) return;
            var back = usable && !_usable;
            _usable = usable;
            _screens = screens;
            if (!usable)
            {
                if (_remote != null) Home(_leftAt, tell: true);
                // Windows did not show the hook what was released meanwhile.
                _orphanKeys.Clear();
                _orphanButtons.Clear();
                SendAway();
            }
            // Windows did not take the releases while it was locked.
            else if (back) LetGo();
            TellStatus();
        }
    }

    /// <summary>The mouse moves to this pixel, which may be past the edge of the screens.</summary>
    public bool Moved(int x, int y)
    {
        lock (_lock)
        {
            if (_remote == null)
            {
                if (_controlledBy != null)
                {
                    // Both mice move one cursor: the other computer goes on from here.
                    var here = _screens.Clamp(x, y);
                    _links.Point(_controlledBy, here.X, here.Y);
                }
                if (!Open || Crossing(_screens, _desk.Self, x, y) is not { } crossing) return false;
                if (_computer.ButtonDown)
                {
                    _push = 0;
                    return false;
                }
                Go(crossing.To, crossing.Side, crossing.Along);
                return true;
            }

            var cursor = _computer.Cursor;
            var (toX, toY) = (_at.X + x - cursor.X, _at.Y + y - cursor.Y);
            var screens = _peers[_remote].Screens;
            if (_remoteButtons.Count == 0 && Crossing(screens, _remote, toX, toY) is { } next)
            {
                if (next.To.Id == _desk.Self) Home(_screens.Enter(Opposite(next.Side), next.Along), tell: true);
                else Go(next.To, next.Side, next.Along);
                return true;
            }
            _at = screens.Clamp(toX, toY);
            _links.Point(_remote, _at.X, _at.Y);
            return true;
        }
    }

    /// <summary>A mouse button goes down or up.</summary>
    public bool Button(MouseButton button, bool down)
    {
        lock (_lock)
        {
            if (_remote == null) return _orphanButtons.Remove(button) && !down;
            if (down) _remoteButtons.Add(button);
            else if (!_remoteButtons.Remove(button)) return false;
            _links.Send(_remote, new ButtonEvent(button, down, _at.X, _at.Y));
            return true;
        }
    }

    /// <summary>The wheel turns.</summary>
    public bool Wheel(int delta, bool horizontal)
    {
        lock (_lock)
        {
            if (_remote == null) return false;
            _links.Send(_remote, new WheelEvent(delta, horizontal));
            return true;
        }
    }

    /// <summary>A key goes down (again, while it is held) or up.</summary>
    public bool Key(ushort virtualKey, ushort scanCode, bool extended, bool down)
    {
        bool paused;
        lock (_lock)
        {
            // Windows makes these up around a real key: the Ctrl of AltGr, a Shift with the
            // number pad. The other computer makes its own.
            if ((scanCode & 0x200) != 0) return _remote != null;

            // Windows reports the right Shift as an extended key, but takes it only as a plain one.
            var key = new KeyEvent(virtualKey, scanCode, extended && virtualKey != VkRightShift, down);
            var id = Id(key);
            if (_orphanKeys.Contains(id))
            {
                if (!down) _orphanKeys.Remove(id);
                return true;
            }

            paused = down && virtualKey == VkM && Held(VkCtrl, VkRightCtrl) && Held(VkAlt, VkRightAlt) && Held(VkShift, VkRightShift);
            if (paused)
            {
                _orphanKeys.Add(id);
                _paused = !_paused;
                _logger.LogInformation("Mouse crossing {State} with Ctrl+Alt+Shift+M", _paused ? "stopped" : "started");
                if (_paused)
                {
                    if (_remote != null) Home(_leftAt, tell: true);
                    SendAway();
                }
                TellStatus();
            }
            else
            {
                // Volume, media and browser keys stay with the keyboard that they are on.
                if (_remote == null || virtualKey is >= 0xA6 and <= 0xB7) return false;
                // Held since before the crossing: Windows here still waits for its release.
                if (!_remoteKeys.ContainsKey(id) && _computer.KeyDown(virtualKey)) return down;
                if (down) _remoteKeys[id] = key;
                else _remoteKeys.Remove(id);
                _links.Send(_remote, key);
            }
        }
        if (paused) PausedChanged?.Invoke();
        return true;
    }

    private bool Open => _usable && !_paused;

    private bool Held(ushort left, ushort right) =>
        _computer.KeyDown(left) || _computer.KeyDown(right) || _remoteKeys.Values.Any(k => k.VirtualKey == left || k.VirtualKey == right);

    /// <summary>The same physical key, whatever Num Lock makes of it.</summary>
    private static int Id(KeyEvent key) => key.ScanCode == 0 ? 0x10000 | key.VirtualKey : key.ScanCode | (key.Extended ? 0x100 : 0);

    private static Side Opposite(Side side) => side switch
    {
        Side.Left => Side.Right,
        Side.Right => Side.Left,
        Side.Top => Side.Bottom,
        _ => Side.Top,
    };

    /// <summary>Whether a mouse that moves to this pixel of a computer has pushed far enough to leave it.</summary>
    private (KvmComputer To, Side Side, double Along)? Crossing(ScreenMap screens, string id, int x, int y)
    {
        if (screens.LeavesOver(x, y) is not { } leaves)
        {
            _push = 0;
            return null;
        }
        if (leaves.Side != _pushSide) _push = 0;
        _pushSide = leaves.Side;
        _push = Math.Min(_push + leaves.By, PushPixels);
        if (_push < PushPixels || _desk.Beside(id, leaves.Side) is not { } to) return null;
        return to.Id == _desk.Self || _peers.TryGetValue(to.Id, out var peer) && peer.Ready && peer.Screens.Any && !_silent.Contains(to.Id)
            ? (to, leaves.Side, leaves.Along)
            : null;
    }

    /// <summary>Takes the mouse on to a computer, over that side of the one that it is on.</summary>
    private void Go(KvmComputer to, Side side, double along)
    {
        if (_remote != null)
        {
            _links.Send(_remote, new LeaveEvent());
            Orphan();
        }
        else
        {
            SendAway();
            _leftAt = _computer.Cursor;
            _computer.HideCursor();
            foreach (var key in Carried.Where(k => _computer.KeyDown(k.VirtualKey)))
            {
                // With AltGr held, this Ctrl is not a key that somebody pressed.
                if (key.VirtualKey == VkCtrl && _computer.KeyDown(VkRightAlt)) continue;
                _input.InjectKeyUp(key.VirtualKey, key.ScanCode, key.Extended);
                _remoteKeys[Id(key)] = key;
            }
        }
        _remote = to.Id;
        _push = 0;
        _at = _peers[to.Id].Screens.Enter(Opposite(side), along);
        _links.Send(to.Id, new EnterEvent(_at.X, _at.Y));
        foreach (var key in _remoteKeys.Values) _links.Send(to.Id, key);
        _logger.LogDebug("The mouse went to {Computer}", to.Name);
    }

    /// <summary>Brings the mouse back to this computer.</summary>
    private void Home((int X, int Y) at, bool tell)
    {
        if (tell) _links.Send(_remote!, new LeaveEvent());
        _remote = null;
        _push = 0;
        _computer.ShowCursor(at.X, at.Y);
        Orphan();
        foreach (var key in _remoteKeys.Values) _input.InjectKeyDown(key.VirtualKey, key.ScanCode, key.Extended);
        _remoteKeys.Clear();
        _logger.LogDebug("The mouse came back");
    }

    /// <summary>What is held on the computer that the mouse leaves stays behind, but for the carried keys.</summary>
    private void Orphan()
    {
        foreach (var (id, key) in _remoteKeys.Where(k => !_usable || Carried.All(c => c.VirtualKey != k.Value.VirtualKey)).ToList())
        {
            _orphanKeys.Add(id);
            _remoteKeys.Remove(id);
        }
        _orphanButtons.UnionWith(_remoteButtons);
        _remoteButtons.Clear();
    }

    /// <summary>Sends the mouse of another computer back to it.</summary>
    private void SendAway()
    {
        if (_controlledBy == null) return;
        _links.Send(_controlledBy, new LeaveEvent());
        _controlledBy = null;
        LetGo();
    }

    /// <summary>Releases what another computer still held here.</summary>
    private void LetGo()
    {
        foreach (var key in _injectedKeys.Values) _input.InjectKeyUp(key.VirtualKey, key.ScanCode, key.Extended);
        foreach (var button in _injectedButtons) _input.InjectMouseUp(button);
        // A locked desktop takes no input, so they are released again once it is back.
        if (!_usable) return;
        _injectedKeys.Clear();
        _injectedButtons.Clear();
    }

    private void TellStatus()
    {
        foreach (var id in _peers.Keys) _links.Send(id, new StatusEvent(Open, _screens));
    }

    private void OnOpened(string id)
    {
        lock (_lock)
        {
            _peers[id] = new StatusEvent(false, ScreenMap.Empty); // until it tells
            _links.Send(id, new StatusEvent(Open, _screens));
        }
    }

    private void OnClosed(string id)
    {
        lock (_lock)
        {
            _peers.Remove(id);
            _silent.Remove(id);
            if (_remote == id) Home(_leftAt, tell: false);
            if (_controlledBy != id) return;
            _controlledBy = null;
            LetGo();
        }
    }

    private void OnSilent(string id)
    {
        lock (_lock)
        {
            _silent.Add(id);
            // Each side tells the other, for when only one of them hears nothing.
            if (_remote == id) Home(_leftAt, tell: true);
            if (_controlledBy == id) SendAway();
        }
    }

    private void OnHeard(string id)
    {
        lock (_lock) _silent.Remove(id);
    }

    private void OnPointed(string id, int x, int y)
    {
        lock (_lock)
        {
            if (_controlledBy == id) _input.InjectMouseMove(x, y);
            else if (_remote == id) _at = _peers[id].Screens.Clamp(x, y);
        }
    }

    private void OnReceived(string id, KvmEvent e)
    {
        lock (_lock)
        {
            if (!_peers.ContainsKey(id)) return; // it closed meanwhile
            switch (e)
            {
                case StatusEvent status:
                    _peers[id] = status;
                    if (_remote != id) break;
                    if (status is { Ready: true, Screens.Any: true }) _at = status.Screens.Clamp(_at.X, _at.Y);
                    else Home(_leftAt, tell: true);
                    break;
                case EnterEvent when !Open:
                    _links.Send(id, new LeaveEvent());
                    break;
                case EnterEvent enter:
                    if (_remote != null) Home(_leftAt, tell: true);
                    if (_controlledBy != id) SendAway();
                    _controlledBy = id;
                    _input.InjectMouseMove(enter.X, enter.Y);
                    break;
                case LeaveEvent:
                    if (_remote == id) Home(_leftAt, tell: false);
                    if (_controlledBy != id) break;
                    _controlledBy = null;
                    LetGo();
                    break;
                case ButtonEvent button when _controlledBy == id:
                    _input.InjectMouseMove(button.X, button.Y);
                    if (button.Down)
                    {
                        _injectedButtons.Add(button.Button);
                        _input.InjectMouseDown(button.Button);
                    }
                    else
                    {
                        _injectedButtons.Remove(button.Button);
                        _input.InjectMouseUp(button.Button);
                    }
                    break;
                case WheelEvent wheel when _controlledBy == id:
                    _input.InjectMouseWheel(wheel.Delta, wheel.Horizontal);
                    break;
                case KeyEvent key when _controlledBy == id:
                    if (key.Down)
                    {
                        _injectedKeys[Id(key)] = key;
                        _input.InjectKeyDown(key.VirtualKey, key.ScanCode, key.Extended);
                    }
                    else
                    {
                        _injectedKeys.Remove(Id(key));
                        _input.InjectKeyUp(key.VirtualKey, key.ScanCode, key.Extended);
                    }
                    break;
            }
        }
    }
}
