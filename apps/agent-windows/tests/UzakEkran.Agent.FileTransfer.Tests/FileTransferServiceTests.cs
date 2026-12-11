using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UzakEkran.Agent.FileTransfer;
using Xunit;

namespace UzakEkran.Agent.FileTransfer.Tests;

public sealed class FileTransferServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "uzak-ft-" + Guid.NewGuid().ToString("N"));
    private readonly string _incoming;
    private readonly string _shared;
    private readonly BlockingCollection<FileMessage> _sent = new();

    public FileTransferServiceTests()
    {
        _incoming = Path.Combine(_root, "in");
        _shared = Path.Combine(_root, "shared");
        Directory.CreateDirectory(_shared);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private FileTransferService Create(Action<FileTransferConfig>? configure = null)
    {
        var config = new FileTransferConfig
        {
            IncomingDirectory = _incoming,
            AllowedRoots = { _shared },
            ChunkSize = 1000,
            WindowBytes = 4000,
            AckEveryBytes = 2000,
        };
        configure?.Invoke(config);
        var service = new FileTransferService(NullLogger<FileTransferService>.Instance, Options.Create(config));
        service.MessageReady += bytes => _sent.Add(FileTransferProtocol.Decode(bytes)!);
        return service;
    }

    private FileMessage Next(FileMessageType type)
    {
        while (_sent.TryTake(out var m, TimeSpan.FromSeconds(5)))
        {
            if (m.Type == type) return m;
        }
        throw new TimeoutException($"No {type} message");
    }

    private static string Id() => FileTransferProtocol.NewId();

    private static void Upload(FileTransferService s, string id, byte[] data, long from = 0, int chunk = 1000)
    {
        for (long o = from; o < data.Length; o += chunk)
        {
            var len = (int)Math.Min(chunk, data.Length - o);
            s.HandleMessage(FileTransferProtocol.Chunk(id, o, data.AsSpan((int)o, len)));
        }
    }

    [Fact]
    public void Upload_is_saved_after_checksum_verification()
    {
        using var s = Create();
        var data = RandomNumberGenerator.GetBytes(10_500);
        var id = Id();

        s.HandleMessage(FileTransferProtocol.Offer(id, data.Length, "rapor.pdf"));
        Assert.Equal(0, Next(FileMessageType.Accept).Offset);
        Upload(s, id, data);
        s.HandleMessage(FileTransferProtocol.Complete(id, SHA256.HashData(data)));

        var result = Next(FileMessageType.Result);
        Assert.Equal(FileTransferStatus.Ok, result.Status);
        Assert.Equal(Path.Combine(_incoming, "rapor.pdf"), result.Text);
        Assert.Equal(data, File.ReadAllBytes(result.Text));
        Assert.Empty(Directory.GetFiles(_incoming, "*.uzpart"));
    }

    [Fact]
    public void Corrupt_upload_is_discarded()
    {
        using var s = Create();
        var data = RandomNumberGenerator.GetBytes(3000);
        var id = Id();
        s.HandleMessage(FileTransferProtocol.Offer(id, data.Length, "a.bin"));
        Upload(s, id, data);
        var wrong = SHA256.HashData(data);
        wrong[0] ^= 1;
        s.HandleMessage(FileTransferProtocol.Complete(id, wrong));

        Assert.Equal(FileTransferStatus.ChecksumMismatch, Next(FileMessageType.Result).Status);
        Assert.Empty(Directory.GetFiles(_incoming));
    }

    [Fact]
    public void Upload_resumes_from_the_bytes_already_written()
    {
        using var s = Create();
        var data = RandomNumberGenerator.GetBytes(6000);
        var id = Id();
        s.HandleMessage(FileTransferProtocol.Offer(id, data.Length, "b.bin"));
        Upload(s, id, data[..2500], chunk: 1000);

        // Reconnect: the panel offers the same id again.
        s.HandleMessage(FileTransferProtocol.Offer(id, data.Length, "b.bin"));
        var accept = Next(FileMessageType.Accept);
        while (accept.Offset == 0) accept = Next(FileMessageType.Accept);
        Assert.Equal(2500, accept.Offset);

        Upload(s, id, data, from: 2500);
        s.HandleMessage(FileTransferProtocol.Complete(id, SHA256.HashData(data)));
        var result = Next(FileMessageType.Result);
        Assert.Equal(FileTransferStatus.Ok, result.Status);
        Assert.Equal(data, File.ReadAllBytes(result.Text));
    }

    [Fact]
    public void Out_of_order_chunk_gets_an_ack_with_the_real_position()
    {
        using var s = Create();
        var id = Id();
        s.HandleMessage(FileTransferProtocol.Offer(id, 5000, "c.bin"));
        s.HandleMessage(FileTransferProtocol.Chunk(id, 3000, new byte[10]));
        Assert.Equal(0, Next(FileMessageType.Ack).Offset);
    }

    [Theory]
    [InlineData(@"..\..\evil.txt", "evil.txt")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("a<b>:c?.txt", "a_b__c_.txt")]
    [InlineData("  .. ", "dosya")]
    public void Names_from_the_panel_become_plain_file_names(string name, string expected)
    {
        Assert.Equal(expected, PathPolicy.SafeFileName(name));
    }

    [Fact]
    public void Existing_files_are_not_overwritten()
    {
        Directory.CreateDirectory(_incoming);
        File.WriteAllText(Path.Combine(_incoming, "x.txt"), "eski");
        using var s = Create();
        var data = new byte[] { 1, 2, 3 };
        var id = Id();
        s.HandleMessage(FileTransferProtocol.Offer(id, 3, "x.txt"));
        Upload(s, id, data);
        s.HandleMessage(FileTransferProtocol.Complete(id, SHA256.HashData(data)));
        Assert.Equal(Path.Combine(_incoming, "x (1).txt"), Next(FileMessageType.Result).Text);
        Assert.Equal("eski", File.ReadAllText(Path.Combine(_incoming, "x.txt")));
    }

    [Fact]
    public void Uploads_over_the_limit_are_rejected()
    {
        using var s = Create(c => c.MaxIncomingBytes = 100);
        s.HandleMessage(FileTransferProtocol.Offer(Id(), 101, "big.bin"));
        Assert.Equal(FileTransferStatus.Rejected, Next(FileMessageType.Result).Status);
    }

    [Fact]
    public void Download_streams_the_file_with_flow_control_and_checksum()
    {
        var data = RandomNumberGenerator.GetBytes(25_000);
        var path = Path.Combine(_shared, "veri.bin");
        File.WriteAllBytes(path, data);
        using var s = Create();
        var id = Id();

        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, id, path));
        var offer = Next(FileMessageType.Offer);
        Assert.Equal(data.Length, offer.Size);
        Assert.Equal("veri.bin", offer.Text);

        s.HandleMessage(FileTransferProtocol.Accept(id, 0));
        var received = new MemoryStream();
        while (true)
        {
            var m = _sent.Take(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
            if (m.Type == FileMessageType.Chunk)
            {
                Assert.Equal(received.Length, m.Offset);
                received.Write(m.Data);
                // Without acks the agent must stop at the window.
                Assert.True(received.Length <= 4000 || received.Length - 4000 <= LastAck);
                if (received.Length % 2000 == 0 || received.Length == data.Length)
                {
                    LastAck = received.Length;
                    s.HandleMessage(FileTransferProtocol.Ack(id, received.Length));
                }
            }
            else if (m.Type == FileMessageType.Complete)
            {
                Assert.Equal(SHA256.HashData(data), m.Data);
                break;
            }
        }
        Assert.Equal(data, received.ToArray());
    }

    private long LastAck;

    [Fact]
    public void Download_resumes_from_the_accepted_offset()
    {
        var data = RandomNumberGenerator.GetBytes(5000);
        var path = Path.Combine(_shared, "r.bin");
        File.WriteAllBytes(path, data);
        using var s = Create(c => c.WindowBytes = 100_000);
        var id = Id();
        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, id, path));
        Next(FileMessageType.Offer);
        s.HandleMessage(FileTransferProtocol.Accept(id, 3000));
        var first = Next(FileMessageType.Chunk);
        Assert.Equal(3000, first.Offset);
        var complete = Next(FileMessageType.Complete);
        Assert.Equal(SHA256.HashData(data), complete.Data);
    }

    [Fact]
    public void Paused_download_sends_nothing_until_resumed()
    {
        var data = RandomNumberGenerator.GetBytes(3000);
        var path = Path.Combine(_shared, "p.bin");
        File.WriteAllBytes(path, data);
        using var s = Create(c => c.WindowBytes = 100_000);
        var id = Id();
        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, id, path));
        Next(FileMessageType.Offer);
        s.HandleMessage(FileTransferProtocol.Control(FileMessageType.Pause, id));
        s.HandleMessage(FileTransferProtocol.Accept(id, 0));
        Assert.False(_sent.TryTake(out _, TimeSpan.FromMilliseconds(300)));
        s.HandleMessage(FileTransferProtocol.Control(FileMessageType.Resume, id));
        Assert.Equal(SHA256.HashData(data), Next(FileMessageType.Complete).Data);
    }

    [Fact]
    public void Download_outside_the_allowed_roots_is_denied()
    {
        var outside = Path.Combine(_root, "secret.txt");
        File.WriteAllText(outside, "x");
        using var s = Create();
        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, Id(), outside));
        Assert.Equal(FileTransferStatus.AccessDenied, Next(FileMessageType.Result).Status);

        var sneaky = Path.Combine(_shared, "..", "secret.txt");
        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, Id(), sneaky));
        Assert.Equal(FileTransferStatus.AccessDenied, Next(FileMessageType.Result).Status);

        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, Id(), @"\\server\share\x.txt"));
        Assert.Equal(FileTransferStatus.AccessDenied, Next(FileMessageType.Result).Status);

        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, Id(), "relative.txt"));
        Assert.Equal(FileTransferStatus.AccessDenied, Next(FileMessageType.Result).Status);
    }

    [Fact]
    public void Missing_file_is_reported()
    {
        using var s = Create();
        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.Download, Id(), Path.Combine(_shared, "yok.txt")));
        Assert.Equal(FileTransferStatus.NotFound, Next(FileMessageType.Result).Status);
    }

    [Fact]
    public void Listing_shows_folders_first_and_stops_at_the_root()
    {
        Directory.CreateDirectory(Path.Combine(_shared, "zeta"));
        File.WriteAllText(Path.Combine(_shared, "alfa.txt"), "12345");
        using var s = Create();

        var roots = s.List("");
        Assert.Null(roots.Parent);
        Assert.Equal(_shared, Assert.Single(roots.Entries).Path);

        var listing = s.List(_shared);
        Assert.Null(listing.Error);
        Assert.Equal("", listing.Parent);
        Assert.Equal(new[] { "zeta", "alfa.txt" }, listing.Entries.Select(e => e.Name));
        Assert.True(listing.Entries[0].Dir);
        Assert.Equal(5, listing.Entries[1].Size);

        var sub = s.List(Path.Combine(_shared, "zeta"));
        Assert.Equal(_shared, sub.Parent);

        Assert.NotNull(s.List(_root).Error);
    }

    [Fact]
    public void List_request_is_answered_on_the_channel()
    {
        using var s = Create();
        var id = Id();
        s.HandleMessage(FileTransferProtocol.PathRequest(FileMessageType.List, id, _shared));
        var m = Next(FileMessageType.Listing);
        Assert.Equal(id, m.Id);
        Assert.Equal(_shared, m.Listing!.Path);
    }

    [Fact]
    public void Browsing_can_be_turned_off()
    {
        using var s = Create(c => c.AllowBrowse = false);
        Assert.NotNull(s.List(_shared).Error);
    }

    [Fact]
    public void Cancel_removes_the_partial_upload()
    {
        using var s = Create();
        var id = Id();
        s.HandleMessage(FileTransferProtocol.Offer(id, 5000, "c.bin"));
        Upload(s, id, new byte[1000]);
        s.HandleMessage(FileTransferProtocol.Control(FileMessageType.Cancel, id));
        Assert.Empty(Directory.GetFiles(_incoming));
    }

    [Fact]
    public void Other_message_types_are_not_handled()
    {
        using var s = Create();
        Assert.False(s.HandleMessage(new byte[] { 0x10, 0, 0 }));
        Assert.True(s.HandleMessage(new byte[] { 0x42, 1 })); // ours, but malformed: ignored
    }

    [Fact]
    public void Pushed_file_is_offered_and_sent_after_the_panel_accepts()
    {
        var data = RandomNumberGenerator.GetBytes(3000);
        var path = Path.Combine(_root, "gonder.txt"); // outside AllowedRoots: pushing is the user's own choice
        File.WriteAllBytes(path, data);
        using var s = Create(c => c.WindowBytes = 100_000);

        var id = s.SendFile(path);
        var offer = Next(FileMessageType.Offer);
        Assert.Equal(id, offer.Id);
        Assert.Equal("gonder.txt", offer.Text);
        Assert.Equal(1, s.PendingPushCount);

        s.HandleMessage(FileTransferProtocol.Accept(id, 0));
        Assert.Equal(SHA256.HashData(data), Next(FileMessageType.Complete).Data);
        s.HandleMessage(FileTransferProtocol.Result(id, FileTransferStatus.Ok));
        Assert.Equal(0, s.PendingPushCount);
    }

    [Fact]
    public void Pushed_offers_are_repeated_when_the_panel_connects()
    {
        var path = Path.Combine(_root, "a.txt");
        File.WriteAllText(path, "x");
        using var s = Create();
        var id = s.SendFile(path);
        Next(FileMessageType.Offer);

        s.PeerConnected();
        Assert.Equal(id, Next(FileMessageType.Offer).Id);
    }

    [Fact]
    public void Declined_push_is_forgotten()
    {
        var path = Path.Combine(_root, "a.txt");
        File.WriteAllText(path, "x");
        using var s = Create();
        var id = s.SendFile(path);
        Next(FileMessageType.Offer);
        s.HandleMessage(FileTransferProtocol.Result(id, FileTransferStatus.Rejected, "hayır"));
        Assert.Equal(0, s.PendingPushCount);
        s.PeerConnected();
        Assert.False(_sent.TryTake(out var m, 200) && m.Type == FileMessageType.Offer && m.Id == id);
    }

    [Fact]
    public void Pushing_a_missing_or_relative_path_throws()
    {
        using var s = Create();
        Assert.Throws<FileNotFoundException>(() => s.SendFile(Path.Combine(_root, "yok.txt")));
        Assert.Throws<ArgumentException>(() => s.SendFile("goreli.txt"));
    }
}
