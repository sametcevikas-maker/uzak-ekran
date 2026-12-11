using System;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Interface for sending Synergy/FileTransfer data over the network transport
/// </summary>
public interface ISynergyTransport
{
    /// <summary>
    /// Sends Synergy protocol data to the remote peer (sync)
    /// </summary>
    void Send(byte[] data);

    /// <summary>
    /// Sends data to the remote peer (async)
    /// </summary>
    Task SendAsync(string peerId, byte[] data, CancellationToken ct = default);

    /// <summary>
    /// Event fired when data is received from a peer
    /// </summary>
    event Action<string, byte[]>? DataReceived;
}