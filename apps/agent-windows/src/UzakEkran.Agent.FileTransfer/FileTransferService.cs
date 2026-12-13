using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace UzakEkran.Agent.FileTransfer;

/// <summary>
/// The agent's side of the file protocol (roadmap 4.1, 4.2, 4.5): saves files the
/// panel sends, serves files and folder listings the panel asks for, with resume,
/// pause and BLAKE3 verification.
/// </summary>
/// <remarks>
/// Transport-agnostic: the owner of the "file" data channel subscribes to
/// <see cref="MessageReady"/> and passes incoming messages to <see cref="HandleMessage"/>.
/// </remarks>
public sealed class FileTransferService : IDisposable
{
    private readonly ILogger<FileTransferService> _logger;
    private readonly FileTransferConfig _config;
    private readonly PathPolicy _policy;
    private readonly ConcurrentDictionary<string, Incoming> _incoming = new();
    private readonly ConcurrentDictionary<string, Outgoing> _outgoing = new();

    /// <summary>Raised with each data-channel message (type byte included) to send to the panel.</summary>
    public event Action<byte[]>? MessageReady;

    /// <summary>Raised when a file from the panel has been saved and verified.</summary>
    public event Action<string>? FileReceived;

    /// <summary>Creates the service.</summary>
    public FileTransferService(ILogger<FileTransferService> logger, IOptions<FileTransferConfig> config)
    {
        _logger = logger;
        _config = config.Value;
        _policy = new PathPolicy(_config.AllowedRoots);
        IncomingDirectory = _config.ResolveIncomingDirectory();
    }

    /// <summary>Where files from the panel are saved.</summary>
    public string IncomingDirectory { get; }

    /// <summary>
    /// Handles one "file" data-channel message (type byte included). Returns false
    /// when it is not a message of this protocol.
    /// </summary>
    public bool HandleMessage(ReadOnlySpan<byte> message)
    {
        if (message.Length == 0 || !FileTransferProtocol.IsProtocolMessage(message[0])) return false;
        var m = FileTransferProtocol.Decode(message);
        if (m == null)
        {
            _logger.LogWarning("Malformed file message (type 0x{Type:x2}, {Bytes} bytes) ignored", message[0], message.Length);
            return true;
        }

        try
        {
            switch (m.Type)
            {
                case FileMessageType.Offer: OnOffer(m); break;
                case FileMessageType.Chunk: OnChunk(m); break;
                case FileMessageType.Complete: OnComplete(m); break;
                case FileMessageType.Download: OnDownload(m); break;
                case FileMessageType.Accept: OnAccept(m); break;
                case FileMessageType.Ack: OnAck(m); break;
                case FileMessageType.List: OnList(m); break;
                case FileMessageType.Cancel: OnCancel(m.Id); break;
                case FileMessageType.Pause: SetPaused(m.Id, true); break;
                case FileMessageType.Resume: SetPaused(m.Id, false); break;
                case FileMessageType.Result: OnResult(m); break;
                case FileMessageType.Listing: break; // the agent does not ask for listings
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File message {Type} for {Id} failed", m.Type, m.Id);
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.IoError, ex.Message));
        }
        return true;
    }

    // ---- Receiving (panel → agent) ---------------------------------------------

    private sealed class Incoming
    {
        public required string Id;
        public required string Name;
        public required long Size;
        public required string PartialPath;
        public FileStream? Stream;
        public long Received;
        public long LastAck;
        public readonly object Gate = new();
    }

    private void OnOffer(FileMessage m)
    {
        if (!_config.Enabled)
        {
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.Rejected, "Bu bilgisayarda dosya alma kapalı"));
            return;
        }
        if (_config.MaxIncomingBytes > 0 && m.Size > _config.MaxIncomingBytes)
        {
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.Rejected, $"Dosya sınırı aşıyor ({_config.MaxIncomingBytes} bayt)"));
            return;
        }

        if (_incoming.TryGetValue(m.Id, out var existing) && existing.Size == m.Size)
        {
            // Resume: keep what we have and ask for the rest.
            lock (existing.Gate)
            {
                existing.Stream ??= new FileStream(existing.PartialPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                existing.Stream.Flush();
                existing.Received = Math.Min(existing.Received, existing.Stream.Length);
                existing.Stream.SetLength(existing.Received);
                existing.Stream.Position = existing.Received;
                existing.LastAck = existing.Received;
                _logger.LogInformation("Resuming upload {Name} at {Offset}/{Size}", existing.Name, existing.Received, existing.Size);
                Send(FileTransferProtocol.Accept(m.Id, existing.Received));
            }
            return;
        }
        if (existing != null) DropIncoming(existing);

        Directory.CreateDirectory(IncomingDirectory);
        var name = PathPolicy.SafeFileName(m.Text);
        var partial = Path.Combine(IncomingDirectory, $"{name}.{m.Id[..8]}.uzpart");
        var state = new Incoming
        {
            Id = m.Id,
            Name = name,
            Size = m.Size,
            PartialPath = partial,
            Stream = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.Read),
        };
        _incoming[m.Id] = state;
        _logger.LogInformation("Receiving {Name} ({Size} bytes)", name, m.Size);
        Send(FileTransferProtocol.Accept(m.Id, 0));
    }

    private void OnChunk(FileMessage m)
    {
        if (!_incoming.TryGetValue(m.Id, out var st)) return;
        lock (st.Gate)
        {
            if (st.Stream == null) return;
            if (m.Offset != st.Received)
            {
                // Left over from before a resume: tell the sender where we are.
                Send(FileTransferProtocol.Ack(m.Id, st.Received));
                return;
            }
            if (st.Received + m.Data.Length > st.Size)
            {
                DropIncoming(st);
                Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.IoError, "Bildirilen boyuttan fazla veri geldi"));
                return;
            }
            st.Stream.Write(m.Data);
            st.Received += m.Data.Length;
            if (st.Received - st.LastAck >= _config.AckEveryBytes || st.Received == st.Size)
            {
                st.LastAck = st.Received;
                Send(FileTransferProtocol.Ack(m.Id, st.Received));
            }
        }
    }

    private void OnComplete(FileMessage m)
    {
        if (!_incoming.TryGetValue(m.Id, out var st)) return;
        lock (st.Gate)
        {
            if (st.Received != st.Size)
            {
                Send(FileTransferProtocol.Ack(m.Id, st.Received));
                return;
            }
            st.Stream?.Dispose();
            st.Stream = null;

            byte[] actual;
            using (var read = File.OpenRead(st.PartialPath)) actual = Blake3.HashData(read);
            if (!CryptographicOperations.FixedTimeEquals(actual, m.Data))
            {
                DropIncoming(st);
                _logger.LogWarning("Upload {Name} failed BLAKE3 verification; discarded", st.Name);
                Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.ChecksumMismatch));
                return;
            }

            var final = PathPolicy.UniquePath(IncomingDirectory, st.Name);
            File.Move(st.PartialPath, final);
            _incoming.TryRemove(m.Id, out _);
            _logger.LogInformation("Received {Path} ({Size} bytes, BLAKE3 verified)", final, st.Size);
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.Ok, final));
            FileReceived?.Invoke(final);
        }
    }

    private void DropIncoming(Incoming st)
    {
        lock (st.Gate)
        {
            st.Stream?.Dispose();
            st.Stream = null;
            try { File.Delete(st.PartialPath); }
            catch (Exception ex) { _logger.LogDebug(ex, "Could not delete {Path}", st.PartialPath); }
        }
        _incoming.TryRemove(st.Id, out _);
    }

    // ---- Sending (agent → panel) -----------------------------------------------

    private sealed class Outgoing
    {
        public required string Id;
        public required string Path;
        public required long Size;
        public long Acked;
        /// <summary>Offered by this machine (Explorer "Send to"), not requested by the panel.</summary>
        public bool Pushed;
        public volatile bool Paused;
        public CancellationTokenSource? Pump;
        public readonly SemaphoreSlim Signal = new(0);
        public readonly object Gate = new();
    }

    private void OnDownload(FileMessage m)
    {
        if (_outgoing.TryGetValue(m.Id, out var again))
        {
            // The panel reconnected and asks again: offer it so it can accept from where it is.
            StopPump(again);
            Send(FileTransferProtocol.Offer(m.Id, again.Size, System.IO.Path.GetFileName(again.Path)));
            return;
        }
        if (!_config.AllowDownload)
        {
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.AccessDenied, "Bu bilgisayardan dosya indirme kapalı"));
            return;
        }
        var full = _policy.Resolve(m.Text);
        if (full == null)
        {
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.AccessDenied, "İzin verilen klasörlerin dışında"));
            return;
        }
        var info = new FileInfo(full);
        if (!info.Exists)
        {
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.NotFound, full));
            return;
        }

        var st = new Outgoing { Id = m.Id, Path = full, Size = info.Length };
        _outgoing[m.Id] = st;
        _logger.LogInformation("Panel asked for {Path} ({Size} bytes)", full, info.Length);
        Send(FileTransferProtocol.Offer(m.Id, info.Length, info.Name));
    }

    private void OnAccept(FileMessage m)
    {
        if (!_outgoing.TryGetValue(m.Id, out var st)) return;
        if (m.Offset < 0 || m.Offset > st.Size)
        {
            _outgoing.TryRemove(m.Id, out _);
            Send(FileTransferProtocol.Result(m.Id, FileTransferStatus.IoError, "Geçersiz devam noktası"));
            return;
        }
        lock (st.Gate)
        {
            StopPump(st);
            st.Acked = m.Offset;
            var cts = new CancellationTokenSource();
            st.Pump = cts;
            _ = Task.Run(() => PumpAsync(st, m.Offset, cts.Token));
        }
    }

    private void OnAck(FileMessage m)
    {
        if (!_outgoing.TryGetValue(m.Id, out var st)) return;
        if (m.Offset > Interlocked.Read(ref st.Acked)) Interlocked.Exchange(ref st.Acked, m.Offset);
        st.Signal.Release();
    }

    private async Task PumpAsync(Outgoing st, long offset, CancellationToken ct)
    {
        try
        {
            await using var fs = new FileStream(st.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: true);
            if (fs.Length != st.Size) throw new IOException("Dosya gönderilirken boyutu değişti");

            var hash = new Blake3();
            var buffer = new byte[Math.Max(_config.ChunkSize, 64 * 1024)];

            // The checksum covers the whole file, so hash what the panel already has.
            for (long pos = 0; pos < offset; )
            {
                var n = await fs.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, offset - pos)), ct);
                if (n == 0) throw new IOException("Dosya beklenenden kısa");
                hash.Update(buffer.AsSpan(0, n));
                pos += n;
            }

            var sent = offset;
            while (sent < st.Size)
            {
                while (st.Paused || sent - Interlocked.Read(ref st.Acked) >= _config.WindowBytes)
                {
                    await st.Signal.WaitAsync(TimeSpan.FromSeconds(1), ct);
                }
                var want = (int)Math.Min(_config.ChunkSize, st.Size - sent);
                var n = await fs.ReadAsync(buffer.AsMemory(0, want), ct);
                if (n == 0) throw new IOException("Dosya beklenenden kısa");
                hash.Update(buffer.AsSpan(0, n));
                ct.ThrowIfCancellationRequested();
                Send(FileTransferProtocol.Chunk(st.Id, sent, buffer.AsSpan(0, n)));
                sent += n;
            }
            ct.ThrowIfCancellationRequested();
            Send(FileTransferProtocol.Complete(st.Id, hash.GetHashAndReset()));
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer Accept, cancelled, or disposed.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Sending {Path} failed", st.Path);
            _outgoing.TryRemove(st.Id, out _);
            Send(FileTransferProtocol.Result(st.Id, FileTransferStatus.IoError, ex.Message));
        }
    }

    private void OnResult(FileMessage m)
    {
        if (_outgoing.TryRemove(m.Id, out var st))
        {
            StopPump(st);
            if (m.Status == FileTransferStatus.Ok)
                _logger.LogInformation("Panel received {Path}", st.Path);
            else
                _logger.LogWarning("Panel did not take {Path}: {Status} {Message}", st.Path, m.Status, m.Text);
        }
        else if (_incoming.TryGetValue(m.Id, out var inc) && m.Status != FileTransferStatus.Ok)
        {
            DropIncoming(inc);
        }
    }

    // ---- Shared ------------------------------------------------------------------

    private void OnCancel(string id)
    {
        if (_incoming.TryGetValue(id, out var inc))
        {
            DropIncoming(inc);
            _logger.LogInformation("Upload {Name} cancelled", inc.Name);
        }
        if (_outgoing.TryRemove(id, out var st))
        {
            StopPump(st);
            _logger.LogInformation("Download of {Path} cancelled", st.Path);
        }
    }

    private void SetPaused(string id, bool paused)
    {
        if (_outgoing.TryGetValue(id, out var st))
        {
            st.Paused = paused;
            st.Signal.Release();
        }
    }

    private static void StopPump(Outgoing st)
    {
        var old = Interlocked.Exchange(ref st.Pump, null);
        // Not disposed: the pump may still be reading the token.
        old?.Cancel();
    }

    // ---- Pushing (Explorer "Send to", roadmap 4.3) ----------------------------------

    /// <summary>
    /// Offers a local file to the connected panel, which asks its user to accept it.
    /// Returns the transfer id. When no panel is connected the offer is repeated by
    /// <see cref="PeerConnected"/>.
    /// </summary>
    public string SendFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("Tam bir dosya yolu gerekli", nameof(path));
        var info = new FileInfo(Path.GetFullPath(path));
        if (!info.Exists) throw new FileNotFoundException("Dosya bulunamadı", info.FullName);

        var id = FileTransferProtocol.NewId();
        _outgoing[id] = new Outgoing { Id = id, Path = info.FullName, Size = info.Length, Pushed = true };
        _logger.LogInformation("Offering {Path} ({Size} bytes) to the panel", info.FullName, info.Length);
        Send(FileTransferProtocol.Offer(id, info.Length, info.Name));
        return id;
    }

    /// <summary>Files offered with <see cref="SendFile"/> that the panel has not finished taking.</summary>
    public int PendingPushCount => _outgoing.Values.Count(o => o.Pushed);

    /// <summary>
    /// Call when the "file" channel opens: repeats offers of pushed files so the panel
    /// can accept them, or continue them from where they stopped.
    /// </summary>
    public void PeerConnected()
    {
        foreach (var st in _outgoing.Values.Where(o => o.Pushed))
        {
            StopPump(st);
            Send(FileTransferProtocol.Offer(st.Id, st.Size, System.IO.Path.GetFileName(st.Path)));
        }
    }

    // ---- Listing -----------------------------------------------------------------

    private void OnList(FileMessage m)
    {
        Send(FileTransferProtocol.Listing(m.Id, List(m.Text)));
    }

    /// <summary>Lists a folder, or the drives (or allowed roots) for "".</summary>
    public DirectoryListing List(string path)
    {
        if (!_config.AllowBrowse)
            return new DirectoryListing { Path = path, Error = "Bu bilgisayarda klasör gezinme kapalı" };

        if (string.IsNullOrEmpty(path)) return ListRoots();

        var full = _policy.Resolve(path);
        if (full == null) return new DirectoryListing { Path = path, Error = "İzin verilen klasörlerin dışında" };
        var dir = new DirectoryInfo(full);
        if (!dir.Exists) return new DirectoryListing { Path = full, Error = "Klasör bulunamadı" };

        var listing = new DirectoryListing { Path = dir.FullName, Parent = ParentOf(dir) };
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System, RecurseSubdirectories = false };
            foreach (var entry in dir.EnumerateFileSystemInfos("*", options))
            {
                if (listing.Entries.Count >= _config.MaxListEntries) break;

                // Skip junction/symlink directories (but allow file reparse points like OneDrive)
                if (entry is DirectoryInfo dirInfo && IsReparsePointDirectory(dirInfo.FullName))
                    continue;

                var isDir = entry is DirectoryInfo;
                long size = 0;
                if (!isDir)
                {
                    try { size = ((FileInfo)entry).Length; } catch (IOException) { }
                }
                listing.Entries.Add(new DirectoryEntry
                {
                    Name = entry.Name,
                    Path = entry.FullName,
                    Dir = isDir,
                    Size = size,
                    Modified = new DateTimeOffset(entry.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                });
            }
        }
        catch (UnauthorizedAccessException)
        {
            return new DirectoryListing { Path = dir.FullName, Parent = listing.Parent, Error = "Bu klasöre erişim izni yok" };
        }
        listing.Entries = listing.Entries
            .OrderByDescending(e => e.Dir)
            .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        return listing;
    }

    /// <summary>Returns true if the directory is a junction or symlink (reparse point).</summary>
    private static bool IsReparsePointDirectory(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return attrs.HasFlag(FileAttributes.ReparsePoint);
        }
        catch
        {
            return false;
        }
    }

    private string ParentOf(DirectoryInfo dir)
    {
        if (_policy.IsRoot(dir.FullName) || dir.Parent == null) return string.Empty;
        return _policy.Resolve(dir.Parent.FullName) == null ? string.Empty : dir.Parent.FullName;
    }

    private DirectoryListing ListRoots()
    {
        var listing = new DirectoryListing { Path = string.Empty, Parent = null };
        if (_policy.Roots.Count > 0)
        {
            foreach (var root in _policy.Roots.Where(Directory.Exists))
                listing.Entries.Add(new DirectoryEntry { Name = root, Path = root, Dir = true });
            return listing;
        }
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType is DriveType.Network or DriveType.NoRootDirectory) continue;
            string label;
            try
            {
                if (!drive.IsReady) continue;
                label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name : $"{drive.VolumeLabel} ({drive.Name.TrimEnd('\\')})";
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            listing.Entries.Add(new DirectoryEntry { Name = label, Path = drive.RootDirectory.FullName, Dir = true });
        }
        return listing;
    }

    private void Send(byte[] message)
    {
        try
        {
            MessageReady?.Invoke(message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send file message");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var st in _outgoing.Values) StopPump(st);
        _outgoing.Clear();
        foreach (var inc in _incoming.Values)
        {
            lock (inc.Gate)
            {
                inc.Stream?.Dispose();
                inc.Stream = null;
            }
        }
    }
}
