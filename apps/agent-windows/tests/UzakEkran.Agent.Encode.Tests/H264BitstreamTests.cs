using UzakEkran.Agent.Encode;
using Xunit;

namespace UzakEkran.Agent.Encode.Tests;

public class H264BitstreamTests
{
    // Real parameter sets from x264 (baseline, 1366x768: 86x48 macroblocks with right cropping,
    // VUI present, an emulation prevention byte in the SPS).
    internal static readonly byte[] Sps1366x768 = Convert.FromHexString("6742c020da01581879bc0440000003004000000f23c60ca8");
    internal static readonly byte[] Pps = Convert.FromHexString("68ce0fc8");
    private static readonly byte[] Aud = { 0x09, 0xF0 };
    private static readonly byte[] IdrSlice = { 0x65, 0x88, 0x84, 0x00, 0x33, 0xFF };
    private static readonly byte[] PSlice = { 0x41, 0x9A, 0x02, 0x04 };

    private static byte[] AnnexB(params byte[][] nals)
    {
        var output = new List<byte>();
        for (var i = 0; i < nals.Length; i++)
        {
            // Encoders mix 4-byte and 3-byte start codes.
            output.AddRange(i % 2 == 0 ? new byte[] { 0, 0, 0, 1 } : new byte[] { 0, 0, 1 });
            output.AddRange(nals[i]);
        }
        return output.ToArray();
    }

    [Fact]
    public void SplitAnnexB_FindsEveryNal_WithBothStartCodeLengths()
    {
        var au = AnnexB(Aud, Sps1366x768, Pps, IdrSlice).Concat(new byte[] { 0, 0 }).ToArray();

        var nals = H264Bitstream.SplitAnnexB(au);

        Assert.Equal(4, nals.Count);
        Assert.Equal(Sps1366x768, au.AsSpan(nals[1].Offset, nals[1].Length).ToArray());
        Assert.Equal(IdrSlice, au.AsSpan(nals[3].Offset, nals[3].Length).ToArray());
        Assert.Equal(new List<int> { 9, 7, 8, 5 }, H264Bitstream.NalTypes(au));
    }

    [Fact]
    public void IsKeyFrame_OnlyForIdr()
    {
        Assert.True(H264Bitstream.IsKeyFrame(AnnexB(Sps1366x768, Pps, IdrSlice)));
        Assert.False(H264Bitstream.IsKeyFrame(AnnexB(PSlice)));
        Assert.False(H264Bitstream.IsKeyFrame(Array.Empty<byte>()));
    }

    [Fact]
    public void Prepare_DropsDelimiters_AndKeepsAKeyframeAsItIs()
    {
        var cache = new H264Bitstream.ParameterSetCache();

        var prepared = cache.Prepare(AnnexB(Aud, Sps1366x768, Pps, IdrSlice), out var isKey);

        Assert.True(isKey);
        Assert.Equal(new List<int> { 7, 8, 5 }, H264Bitstream.NalTypes(prepared));
        Assert.Equal(Sps1366x768, cache.Sps);
        Assert.Equal(Pps, cache.Pps);
    }

    [Fact]
    public void Prepare_PutsRememberedParameterSetsInFrontOfALaterIdr()
    {
        // Some hardware encoders send SPS/PPS only with the first frame; a browser that joins
        // later (or lost packets) needs them with every keyframe.
        var cache = new H264Bitstream.ParameterSetCache();
        cache.Prepare(AnnexB(Sps1366x768, Pps, IdrSlice), out _);

        var p = cache.Prepare(AnnexB(Aud, PSlice), out var pIsKey);
        var idr = cache.Prepare(AnnexB(Aud, IdrSlice), out var idrIsKey);

        Assert.False(pIsKey);
        Assert.Equal(new List<int> { 1 }, H264Bitstream.NalTypes(p));
        Assert.True(idrIsKey);
        Assert.Equal(new List<int> { 7, 8, 5 }, H264Bitstream.NalTypes(idr));
        var nals = H264Bitstream.SplitAnnexB(idr!);
        Assert.Equal(Sps1366x768, idr.AsSpan(nals[0].Offset, nals[0].Length).ToArray());
        Assert.Equal(IdrSlice, idr.AsSpan(nals[2].Offset, nals[2].Length).ToArray());
    }

    [Fact]
    public void Prepare_LearnsFromASequenceHeader()
    {
        var cache = new H264Bitstream.ParameterSetCache();
        cache.Learn(AnnexB(Sps1366x768, Pps));

        var idr = cache.Prepare(AnnexB(IdrSlice), out var isKey);

        Assert.True(isKey);
        Assert.Equal(new List<int> { 7, 8, 5 }, H264Bitstream.NalTypes(idr));
    }

    [Fact]
    public void Prepare_ReturnsNull_ForOnlyADelimiter()
    {
        Assert.Null(new H264Bitstream.ParameterSetCache().Prepare(AnnexB(Aud), out _));
    }

    [Fact]
    public void TryParseSps_ReadsProfileLevelAndCroppedSize()
    {
        Assert.True(H264Bitstream.TryParseSps(Sps1366x768, out var sps));

        Assert.Equal(66, sps.ProfileIdc);
        Assert.Equal(1366, sps.Width);
        Assert.Equal(768, sps.Height);
        Assert.Equal("42c020", sps.ProfileLevelId);
    }

    [Fact]
    public void TryParseSps_RejectsOtherNals()
    {
        Assert.False(H264Bitstream.TryParseSps(Pps, out _));
        Assert.False(H264Bitstream.TryParseSps(new byte[] { 0x67, 0x42 }, out _));
    }
}
