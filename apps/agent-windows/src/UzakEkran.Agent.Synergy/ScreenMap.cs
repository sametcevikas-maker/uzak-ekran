namespace UzakEkran.Agent.Synergy;

/// <summary>A monitor, in pixels of the computer's desktop.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height, bool Primary = false)
{
    /// <summary>First column to the right of it.</summary>
    public int Right => X + Width;
    /// <summary>First row below it.</summary>
    public int Bottom => Y + Height;

    internal bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;

    internal (int X, int Y) Clamp(int x, int y) => (Math.Clamp(x, X, Right - 1), Math.Clamp(y, Y, Bottom - 1));
}

/// <summary>A computer's monitors: where the mouse can be, and where it leaves and enters.</summary>
public sealed class ScreenMap : IEquatable<ScreenMap>
{
    /// <summary>
    /// This close to a corner the mouse does not leave: people throw it there to
    /// close a window.
    /// </summary>
    public const int CornerPixels = 24;

    /// <summary>A computer whose monitors are not known.</summary>
    public static ScreenMap Empty { get; } = new([]);

    /// <summary>A map of these monitors; those without a size are left out.</summary>
    public ScreenMap(IEnumerable<ScreenRect> screens) =>
        Screens = screens.Where(s => s.Width > 0 && s.Height > 0).ToArray();

    /// <summary>The monitors.</summary>
    public IReadOnlyList<ScreenRect> Screens { get; }

    /// <summary>Whether there is a monitor at all.</summary>
    public bool Any => Screens.Count > 0;

    /// <summary>The middle of the primary monitor.</summary>
    public (int X, int Y) Center
    {
        get
        {
            var s = Screens.FirstOrDefault(s => s.Primary, Screens.FirstOrDefault());
            return (s.X + s.Width / 2, s.Y + s.Height / 2);
        }
    }

    /// <summary>Whether this pixel is on a monitor.</summary>
    public bool Contains(int x, int y) => Screens.Any(s => s.Contains(x, y));

    /// <summary>The closest pixel that is on a monitor.</summary>
    public (int X, int Y) Clamp(int x, int y) => Any
        ? Screens.Select(s => s.Clamp(x, y)).MinBy(p => Distance(p, x, y))
        : (x, y);

    private static long Distance((int X, int Y) p, int x, int y)
    {
        long dx = p.X - x, dy = p.Y - y;
        return dx * dx + dy * dy;
    }

    /// <summary>
    /// The side over which a mouse moved to this pixel, by how much, and how far along that
    /// side (0 to 1). Null on a monitor, in a corner, and at an edge that is not the outermost.
    /// </summary>
    public (Side Side, int By, double Along)? LeavesOver(int x, int y)
    {
        if (!Any || Contains(x, y)) return null;
        var (edgeX, edgeY) = Clamp(x, y);
        int dx = x - edgeX, dy = y - edgeY;
        var side = Math.Abs(dx) >= Math.Abs(dy)
            ? dx > 0 ? Side.Right : Side.Left
            : dy > 0 ? Side.Bottom : Side.Top;
        var vertical = side is Side.Left or Side.Right;
        var (from, to) = Span(side);
        var at = vertical ? edgeY : edgeX;
        if (!At(side).Any(s => s.Contains(edgeX, edgeY)) || at < from + CornerPixels || at >= to - CornerPixels) return null;
        return (side, Math.Max(Math.Abs(dx), Math.Abs(dy)), (at - from) / (double)Math.Max(1, to - 1 - from));
    }

    /// <summary>The pixel where a mouse comes in over a side.</summary>
    public (int X, int Y) Enter(Side side, double along)
    {
        var (from, to) = Span(side);
        var at = from + (int)Math.Round(Math.Clamp(along, 0, 1) * (to - 1 - from));
        var outer = Outer(side);
        // Two monitors at that side may have a gap between them.
        return new ScreenMap(At(side)).Clamp(side is Side.Left or Side.Right ? outer : at, side is Side.Left or Side.Right ? at : outer);
    }

    /// <summary>The outermost row or column of pixels on a side.</summary>
    private int Outer(Side side) => side switch
    {
        Side.Left => Screens.Min(s => s.X),
        Side.Right => Screens.Max(s => s.Right) - 1,
        Side.Top => Screens.Min(s => s.Y),
        _ => Screens.Max(s => s.Bottom) - 1,
    };

    /// <summary>The monitors that reach a side.</summary>
    private IEnumerable<ScreenRect> At(Side side)
    {
        var outer = Outer(side);
        return Screens.Where(s => side switch
        {
            Side.Left => s.X == outer,
            Side.Right => s.Right - 1 == outer,
            Side.Top => s.Y == outer,
            _ => s.Bottom - 1 == outer,
        });
    }

    private (int From, int To) Span(Side side) => side is Side.Left or Side.Right
        ? (At(side).Min(s => s.Y), At(side).Max(s => s.Bottom))
        : (At(side).Min(s => s.X), At(side).Max(s => s.Right));

    /// <inheritdoc />
    public bool Equals(ScreenMap? other) => other != null && Screens.SequenceEqual(other.Screens);
    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as ScreenMap);
    /// <inheritdoc />
    public override int GetHashCode() => Screens.Count == 0 ? 0 : HashCode.Combine(Screens.Count, Screens[0]);
}
