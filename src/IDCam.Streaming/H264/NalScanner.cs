namespace IDCam.Streaming.H264;

public static class NalScanner
{
    /// <summary>Cari start code (00 00 01 atau 00 00 00 01) mulai dari <paramref name="from"/>.</summary>
    public static bool NextStartCode(ReadOnlySpan<byte> data, int from, out int index, out int length)
    {
        for (var i = Math.Max(0, from); i + 2 < data.Length; i++)
        {
            if (data[i + 2] > 1) { i += 2; continue; }   // byte ketiga bukan 0/1: tidak mungkin ada start code yang mencakupnya
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (i > 0 && data[i - 1] == 0) { index = i - 1; length = 4; }
                else { index = i; length = 3; }
                return true;
            }
        }
        index = -1;
        length = 0;
        return false;
    }
}

/// <summary>Penghitung NAL unit pada aliran Annex-B yang datang dalam potongan acak (batas potongan boleh di tengah start code).</summary>
public sealed class NalCounter
{
    private int _zeros;            // jumlah byte 0x00 beruntun di ujung data sebelumnya
    private bool _expectNalHeader; // byte berikutnya adalah header NAL

    public long TotalNalUnits { get; private set; }
    public long IdrFrames { get; private set; }      // NAL tipe 5
    public long NonIdrFrames { get; private set; }   // NAL tipe 1
    public long ParameterSets { get; private set; }  // SPS (7) + PPS (8)

    public void Feed(ReadOnlySpan<byte> chunk)
    {
        foreach (var b in chunk)
        {
            if (_expectNalHeader)
            {
                _expectNalHeader = false;
                TotalNalUnits++;
                switch (b & 0x1F)
                {
                    case 5: IdrFrames++; break;
                    case 1: NonIdrFrames++; break;
                    case 7:
                    case 8: ParameterSets++; break;
                }
                _zeros = 0;
                continue;
            }

            if (b == 0) { if (_zeros < 3) _zeros++; }
            else if (b == 1 && _zeros >= 2) { _expectNalHeader = true; _zeros = 0; }
            else _zeros = 0;
        }
    }
}
