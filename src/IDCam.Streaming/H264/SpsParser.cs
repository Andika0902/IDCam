namespace IDCam.Streaming.H264;

public readonly record struct VideoDimensions(int Width, int Height);

/// <summary>Membaca ukuran gambar (setelah cropping) dari NAL SPS H.264 (ITU-T H.264 bagian 7.3.2.1.1).</summary>
public static class SpsParser
{
    private static readonly int[] HighProfiles = { 100, 110, 122, 244, 44, 83, 86, 118, 128, 138, 139, 134, 135 };

    /// <summary>Cari SPS lengkap pertama di aliran Annex-B. SPS dianggap lengkap bila diikuti start code berikutnya.</summary>
    public static bool TryFindDimensions(ReadOnlySpan<byte> annexB, out VideoDimensions dimensions)
    {
        dimensions = default;
        var start = 0;
        while (NalScanner.NextStartCode(annexB, start, out var codeAt, out var codeLength))
        {
            var payloadStart = codeAt + codeLength;
            if (payloadStart >= annexB.Length) break;

            var nalType = annexB[payloadStart] & 0x1F;
            if (nalType == 7)
            {
                var hasEnd = NalScanner.NextStartCode(annexB, payloadStart, out var endAt, out _);
                if (!hasEnd) return false;               // SPS belum selesai diterima
                try
                {
                    dimensions = Parse(annexB[(payloadStart + 1)..endAt]);
                    return true;
                }
                catch (FormatException)
                {
                    return false;
                }
            }
            start = payloadStart;
        }
        return false;
    }

    /// <summary>Parse isi SPS (tanpa byte header NAL). Emulation prevention byte dibuang di sini.</summary>
    public static VideoDimensions Parse(ReadOnlySpan<byte> spsPayload)
    {
        var rbsp = RemoveEmulationPrevention(spsPayload);
        var r = new BitReader(rbsp);

        var profile = r.ReadBits(8);
        r.ReadBits(8);   // constraint flags + reserved
        r.ReadBits(8);   // level_idc
        r.ReadUe();      // seq_parameter_set_id

        uint chromaFormat = 1;
        if (Array.IndexOf(HighProfiles, profile) >= 0)
        {
            chromaFormat = r.ReadUe();
            if (chromaFormat == 3) r.ReadBit();      // separate_colour_plane_flag
            r.ReadUe();                              // bit_depth_luma_minus8
            r.ReadUe();                              // bit_depth_chroma_minus8
            r.ReadBit();                             // qpprime_y_zero_transform_bypass_flag
            if (r.ReadBit() == 1)                    // seq_scaling_matrix_present_flag
            {
                var lists = chromaFormat != 3 ? 8 : 12;
                for (var i = 0; i < lists; i++)
                    if (r.ReadBit() == 1) SkipScalingList(ref r, i < 6 ? 16 : 64);
            }
        }

        r.ReadUe();                                  // log2_max_frame_num_minus4
        var pocType = r.ReadUe();
        if (pocType == 0) r.ReadUe();                // log2_max_pic_order_cnt_lsb_minus4
        else if (pocType == 1)
        {
            r.ReadBit();                             // delta_pic_order_always_zero_flag
            r.ReadSe();                              // offset_for_non_ref_pic
            r.ReadSe();                              // offset_for_top_to_bottom_field
            var cycle = r.ReadUe();
            if (cycle > 255) throw new FormatException("SPS tidak valid.");
            for (var i = 0; i < cycle; i++) r.ReadSe();
        }

        r.ReadUe();                                  // max_num_ref_frames
        r.ReadBit();                                 // gaps_in_frame_num_value_allowed_flag
        var widthMbs = r.ReadUe() + 1;
        var heightMapUnits = r.ReadUe() + 1;
        var frameMbsOnly = r.ReadBit();
        if (frameMbsOnly == 0) r.ReadBit();          // mb_adaptive_frame_field_flag
        r.ReadBit();                                 // direct_8x8_inference_flag

        uint cropLeft = 0, cropRight = 0, cropTop = 0, cropBottom = 0;
        if (r.ReadBit() == 1)
        {
            cropLeft = r.ReadUe();
            cropRight = r.ReadUe();
            cropTop = r.ReadUe();
            cropBottom = r.ReadUe();
        }

        var cropUnitX = chromaFormat == 0 || chromaFormat == 3 ? 1 : 2;
        var cropUnitY = (chromaFormat == 1 ? 2 : 1) * (2 - frameMbsOnly);

        var width = (long)widthMbs * 16 - (long)cropUnitX * (cropLeft + cropRight);
        var height = (long)(2 - frameMbsOnly) * heightMapUnits * 16 - (long)cropUnitY * (cropTop + cropBottom);
        if (width is < 16 or > 16384 || height is < 16 or > 16384) throw new FormatException("Ukuran SPS tidak masuk akal.");
        return new VideoDimensions((int)width, (int)height);
    }

    private static void SkipScalingList(ref BitReader r, int size)
    {
        var last = 8;
        var next = 8;
        for (var j = 0; j < size; j++)
        {
            if (next != 0)
            {
                var delta = r.ReadSe();
                next = (last + delta + 256) % 256;
            }
            last = next == 0 ? last : next;
        }
    }

    private static byte[] RemoveEmulationPrevention(ReadOnlySpan<byte> data)
    {
        var result = new List<byte>(data.Length);
        var zeros = 0;
        foreach (var b in data)
        {
            if (zeros >= 2 && b == 0x03) { zeros = 0; continue; }
            result.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }
        return result.ToArray();
    }
}
