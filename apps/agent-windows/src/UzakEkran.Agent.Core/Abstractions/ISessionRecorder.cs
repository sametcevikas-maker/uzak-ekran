using System;
using System.Collections.Generic;
using UzakEkran.Agent.Core.Models;

namespace UzakEkran.Agent.Core.Abstractions;

/// <summary>
/// Writes the picture a panel is being sent to a file, from when the panel asks for it until it
/// says stop (docs/adr/009). It never starts by itself.
/// </summary>
public interface ISessionRecorder
{
    /// <summary>What to tell the panel now.</summary>
    RecordingState State { get; }

    /// <summary><see cref="State"/> changed in more than its length.</summary>
    event Action? StateChanged;

    /// <summary>
    /// Starts a recording; does nothing while one is on. It begins with the next keyframe, so ask
    /// the encoder for one.
    /// </summary>
    void Start();

    /// <summary>Ends the recording and saves it.</summary>
    void Stop();

    /// <summary>
    /// The next encoded frame sent to the panel. Cheap while nothing is recorded; never waits for
    /// the disk. The recorder keeps <paramref name="frame"/>, so the caller must not reuse it.
    /// </summary>
    /// <param name="codec">"h264" (Annex B, SPS and PPS in front of every keyframe) or "vp8".</param>
    /// <param name="frame">The encoded frame.</param>
    /// <param name="elapsed">Time since the previous frame in 1/90000 s; 0 for a session's first.</param>
    void AddFrame(string codec, byte[] frame, uint elapsed);
}

/// <summary>The recordings saved on this computer.</summary>
public interface IRecordingLibrary
{
    /// <summary>All finished recordings, newest first.</summary>
    IReadOnlyList<RecordingInfo> List();

    /// <summary>Deletes a recording. False when there is none with this id.</summary>
    bool Delete(string id);

    /// <summary>
    /// Part of a recording's file: at most <paramref name="length"/> bytes from
    /// <paramref name="offset"/>, fewer at its end. Null when there is no such recording.
    /// </summary>
    byte[]? Read(string id, long offset, int length);
}
