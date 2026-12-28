using System.Text.Json;

namespace UzakEkran.Agent.Synergy;

/// <summary>A side of a computer's screens.</summary>
public enum Side
{
    /// <summary>Left edge.</summary>
    Left,
    /// <summary>Right edge.</summary>
    Right,
    /// <summary>Top edge.</summary>
    Top,
    /// <summary>Bottom edge.</summary>
    Bottom,
}

/// <summary>A computer on the desk and the IDs of those beside it.</summary>
public sealed record KvmComputer(string Id, string Name, bool Online, string? Left, string? Right, string? Up, string? Down)
{
    /// <summary>The computer on that side, or null.</summary>
    public string? Beside(Side side)
    {
        var id = side switch { Side.Left => Left, Side.Right => Right, Side.Top => Up, _ => Down };
        return string.IsNullOrEmpty(id) ? null : id;
    }
}

/// <summary>
/// The computers that the mouse can move between, as the control plane tells them
/// ("kvm-desk", docs/adr/021). Empty when this computer has none beside it.
/// </summary>
public sealed class KvmDesk
{
    /// <summary>No computers.</summary>
    public static KvmDesk Empty { get; } = new(string.Empty, []);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, KvmComputer> _computers;

    /// <summary>A desk with these computers, <paramref name="self"/> among them.</summary>
    public KvmDesk(string self, IEnumerable<KvmComputer> computers)
    {
        Self = self;
        _computers = computers.ToDictionary(c => c.Id);
    }

    /// <summary>This computer's ID.</summary>
    public string Self { get; }

    /// <summary>The other computers.</summary>
    public IEnumerable<KvmComputer> Others => _computers.Values.Where(c => c.Id != Self);

    /// <summary>The computer on that side of another one, or null.</summary>
    public KvmComputer? Beside(string id, Side side) =>
        _computers.GetValueOrDefault(id)?.Beside(side) is { } next ? _computers.GetValueOrDefault(next) : null;

    /// <summary>The computer with this ID, or null.</summary>
    public KvmComputer? Find(string id) => _computers.GetValueOrDefault(id);

    /// <summary>Reads the payload of a "kvm-desk" message.</summary>
    public static KvmDesk Parse(JsonElement payload)
    {
        var dto = payload.Deserialize<Dto>(Json);
        return dto?.Self is { Length: > 0 } self && dto.Computers != null ? new KvmDesk(self, dto.Computers) : Empty;
    }

    private sealed record Dto(string? Self, List<KvmComputer>? Computers);
}
