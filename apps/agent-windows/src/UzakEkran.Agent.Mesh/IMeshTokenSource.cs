namespace UzakEkran.Agent.Mesh;

/// <summary>Gives the node access token that meshd uses for the control plane.</summary>
public interface IMeshTokenSource
{
    /// <summary>A token valid for at least a minute, or null when none can be obtained now.</summary>
    Task<string?> GetTokenAsync(CancellationToken cancellationToken);
}

/// <summary>An <see cref="IMeshTokenSource"/> backed by a delegate (the agent's ControlPlaneAuthClient).</summary>
public sealed class DelegateMeshTokenSource : IMeshTokenSource
{
    private readonly Func<CancellationToken, Task<string?>> _get;

    public DelegateMeshTokenSource(Func<CancellationToken, Task<string?>> get) => _get = get;

    public Task<string?> GetTokenAsync(CancellationToken cancellationToken) => _get(cancellationToken);
}
