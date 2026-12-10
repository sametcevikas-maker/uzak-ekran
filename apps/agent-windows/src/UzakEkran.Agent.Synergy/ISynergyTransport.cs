using System;

namespace UzakEkran.Agent.Synergy;

/// <summary>
/// Interface for sending Synergy data over the network transport
/// </summary>
public interface ISynergyTransport
{
    /// <summary>
    /// Sends Synergy protocol data to the remote peer
    /// </summary>
    void Send(byte[] data);
}