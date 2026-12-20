using System;
using System.Collections.Generic;

namespace UzakEkran.Agent.Encode;

/// <summary>
/// H.264 Annex B helpers: splits an access unit into NAL units, tells keyframes apart and makes
/// every keyframe self-contained (SPS and PPS in front of the IDR slice), which a browser joining
/// mid-stream needs before it can decode anything.
/// </summary>
public static class H264Bitstream
{
    public const int NalSlice = 1;
    public const int NalIdr = 5;
    public const int NalSei = 6;
    public const int NalSps = 7;
    public const int NalPps = 8;
    public const int NalAud = 9;

    /// <summary>NAL unit type (low 5 bits of the NAL header byte).</summary>
    public static int NalType(byte header) => header & 0x1F;

    /// <summary>
    /// The NAL units of an Annex B buffer as (offset, length) without their start codes.
    /// Trailing zero bytes (trailing_zero_8bits) are not part of a NAL unit.
    /// </summary>
    public static List<(int Offset, int Length)> SplitAnnexB(ReadOnlySpan<byte> data)
    {
        var nals = new List<(int, int)>();
        var start = -1;
        var i = 0;
        while (i + 2 < data.Length)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0)
                {
                    nals.Add((start, TrimZeros(data, start, i) - start));
                }
                i += 3;
                start = i;
                continue;
            }
            i++;
        }
        if (start >= 0 && start < data.Length)
        {
            nals.Add((start, TrimZeros(data, start, data.Length) - start));
        }
        nals.RemoveAll(n => n.Item2 <= 0);
        return nals;
    }

    private static int TrimZeros(ReadOnlySpan<byte> data, int start, int end)
    {
        while (end > start && data[end - 1] == 0)
        {
            end--;
        }
        return end;
    }

    /// <summary>True when the access unit holds an IDR slice.</summary>
    public static bool IsKeyFrame(ReadOnlySpan<byte> accessUnit)
    {
        foreach (var (offset, length) in SplitAnnexB(accessUnit))
        {
            if (length > 0 && NalType(accessUnit[offset]) == NalIdr)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The NAL unit types of an access unit, in order (for logs and tests).</summary>
    public static List<int> NalTypes(ReadOnlySpan<byte> accessUnit)
    {
        var types = new List<int>();
        foreach (var (offset, length) in SplitAnnexB(accessUnit))
        {
            if (length > 0) types.Add(NalType(accessUnit[offset]));
        }
        return types;
    }

    /// <summary>
    /// Keeps the stream's latest SPS and PPS so every keyframe can carry them.
    /// </summary>
    public sealed class ParameterSetCache
    {
        private byte[]? _sps;
        private byte[]? _pps;

        /// <summary>The latest SPS (without start code), or null before the first one.</summary>
        public byte[]? Sps => _sps;

        /// <summary>The latest PPS (without start code), or null before the first one.</summary>
        public byte[]? Pps => _pps;

        /// <summary>Stores parameter sets from a sequence header (e.g. MF_MT_MPEG_SEQUENCE_HEADER).</summary>
        public void Learn(ReadOnlySpan<byte> annexB)
        {
            foreach (var (offset, length) in SplitAnnexB(annexB))
            {
                var nal = annexB.Slice(offset, length);
                switch (NalType(nal[0]))
                {
                    case NalSps: _sps = nal.ToArray(); break;
                    case NalPps: _pps = nal.ToArray(); break;
                }
            }
        }

        /// <summary>
        /// Rewrites an encoder's access unit for RTP: drops access unit delimiters (a packet each,
        /// no use to the browser), remembers the latest SPS/PPS and puts them in front of an IDR
        /// slice that comes without them (some hardware encoders send them only once, with the
        /// first frame). Returns null when nothing but delimiters was left.
        /// </summary>
        public byte[]? Prepare(ReadOnlySpan<byte> accessUnit, out bool isKeyFrame)
        {
            isKeyFrame = false;
            var nals = SplitAnnexB(accessUnit);
            var hasSps = false;
            var hasPps = false;
            var total = 0;
            foreach (var (offset, length) in nals)
            {
                var type = NalType(accessUnit[offset]);
                switch (type)
                {
                    case NalSps:
                        hasSps = true;
                        _sps = accessUnit.Slice(offset, length).ToArray();
                        break;
                    case NalPps:
                        hasPps = true;
                        _pps = accessUnit.Slice(offset, length).ToArray();
                        break;
                    case NalIdr:
                        isKeyFrame = true;
                        break;
                }
                if (type != NalAud)
                {
                    total += 4 + length;
                }
            }

            var prependSps = isKeyFrame && !hasSps && _sps != null;
            var prependPps = isKeyFrame && !hasPps && _pps != null;
            if (prependSps) total += 4 + _sps!.Length;
            if (prependPps) total += 4 + _pps!.Length;
            if (total == 0)
            {
                return null;
            }

            var output = new byte[total];
            var position = 0;
            void Put(ReadOnlySpan<byte> nal)
            {
                output[position + 3] = 1;
                position += 4;
                nal.CopyTo(output.AsSpan(position));
                position += nal.Length;
            }

            var parameterSetsWritten = false;
            foreach (var (offset, length) in nals)
            {
                var nal = accessUnit.Slice(offset, length);
                var type = NalType(nal[0]);
                if (type == NalAud)
                {
                    continue;
                }
                if (!parameterSetsWritten && (prependSps || prependPps) && (type == NalIdr || type == NalSei || type == NalSlice))
                {
                    if (prependSps) Put(_sps);
                    if (prependPps) Put(_pps);
                    parameterSetsWritten = true;
                }
                Put(nal);
            }
            return output;
        }
    }

    /// <summary>What a sequence parameter set says about the stream.</summary>
    public readonly record struct SpsInfo(int ProfileIdc, int ConstraintFlags, int LevelIdc, int Width, int Height)
    {
        /// <summary>The SDP profile-level-id, e.g. 42e01f.</summary>
        public string ProfileLevelId => $"{ProfileIdc:x2}{ConstraintFlags:x2}{LevelIdc:x2}";
    }

    /// <summary>Reads profile, level and picture size from an SPS NAL unit (with its header byte).</summary>
    public static bool TryParseSps(ReadOnlySpan<byte> spsNal, out SpsInfo info)
    {
        info = default;
        if (spsNal.Length < 4 || NalType(spsNal[0]) != NalSps)
        {
            return false;
        }

        try
        {
            var reader = new BitReader(RemoveEmulationPrevention(spsNal[1..]));
            var profile = reader.Bits(8);
            var constraints = reader.Bits(8);
            var level = reader.Bits(8);
            reader.Ue(); // seq_parameter_set_id

            var chromaFormat = 1;
            if (profile is 100 or 110 or 122 or 244 or 44 or 83 or 86 or 118 or 128 or 138 or 139 or 134 or 135)
            {
                chromaFormat = reader.Ue();
                if (chromaFormat == 3) reader.Bits(1); // separate_colour_plane_flag
                reader.Ue(); // bit_depth_luma_minus8
                reader.Ue(); // bit_depth_chroma_minus8
                reader.Bits(1); // qpprime_y_zero_transform_bypass_flag
                if (reader.Bits(1) == 1) // seq_scaling_matrix_present_flag
                {
                    var lists = chromaFormat != 3 ? 8 : 12;
                    for (var i = 0; i < lists; i++)
                    {
                        if (reader.Bits(1) == 1)
                        {
                            SkipScalingList(ref reader, i < 6 ? 16 : 64);
                        }
                    }
                }
            }

            reader.Ue(); // log2_max_frame_num_minus4
            var pocType = reader.Ue();
            if (pocType == 0)
            {
                reader.Ue(); // log2_max_pic_order_cnt_lsb_minus4
            }
            else if (pocType == 1)
            {
                reader.Bits(1); // delta_pic_order_always_zero_flag
                reader.Se(); // offset_for_non_ref_pic
                reader.Se(); // offset_for_top_to_bottom_field
                var cycle = reader.Ue();
                for (var i = 0; i < cycle; i++) reader.Se();
            }
            reader.Ue(); // max_num_ref_frames
            reader.Bits(1); // gaps_in_frame_num_value_allowed_flag
            var widthMbs = reader.Ue() + 1;
            var heightMapUnits = reader.Ue() + 1;
            var frameMbsOnly = reader.Bits(1);
            if (frameMbsOnly == 0) reader.Bits(1); // mb_adaptive_frame_field_flag
            reader.Bits(1); // direct_8x8_inference_flag

            var width = widthMbs * 16;
            var height = heightMapUnits * 16 * (2 - frameMbsOnly);
            if (reader.Bits(1) == 1) // frame_cropping_flag
            {
                int left = reader.Ue(), right = reader.Ue(), top = reader.Ue(), bottom = reader.Ue();
                var cropUnitX = chromaFormat is 1 or 2 ? 2 : 1;
                var cropUnitY = (chromaFormat == 1 ? 2 : 1) * (2 - frameMbsOnly);
                width -= (left + right) * cropUnitX;
                height -= (top + bottom) * cropUnitY;
            }

            info = new SpsInfo(profile, constraints, level, width, height);
            return width > 0 && height > 0;
        }
        catch (IndexOutOfRangeException)
        {
            return false;
        }
    }

    private static void SkipScalingList(ref BitReader reader, int size)
    {
        int last = 8, next = 8;
        for (var j = 0; j < size; j++)
        {
            if (next != 0)
            {
                next = (last + reader.Se() + 256) % 256;
            }
            last = next == 0 ? last : next;
        }
    }

    private static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> rbsp)
    {
        var output = new List<byte>(rbsp.Length);
        var zeros = 0;
        foreach (var b in rbsp)
        {
            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }
            output.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return output.ToArray();
    }

    private ref struct BitReader
    {
        private readonly byte[] _data;
        private int _bit;

        public BitReader(byte[] data)
        {
            _data = data;
            _bit = 0;
        }

        public int Bits(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++)
            {
                var b = _data[_bit >> 3];
                value = (value << 1) | ((b >> (7 - (_bit & 7))) & 1);
                _bit++;
            }
            return value;
        }

        public int Ue()
        {
            var zeros = 0;
            while (Bits(1) == 0)
            {
                if (++zeros > 31) throw new IndexOutOfRangeException("Bad exp-Golomb code");
            }
            return zeros == 0 ? 0 : (1 << zeros) - 1 + Bits(zeros);
        }

        public int Se()
        {
            var k = Ue();
            return (k & 1) == 1 ? (k + 1) / 2 : -(k / 2);
        }
    }
}
