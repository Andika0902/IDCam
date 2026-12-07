namespace IDCam.Streaming.H264;

/// <summary>Pembaca bit untuk RBSP H.264 (big-endian, Exp-Golomb). Melempar <see cref="FormatException"/> bila data habis.</summary>
internal ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _data;
    private int _bit;

    public BitReader(ReadOnlySpan<byte> rbsp) { _data = rbsp; _bit = 0; }

    public int ReadBit()
    {
        var byteIndex = _bit >> 3;
        if (byteIndex >= _data.Length) throw new FormatException("SPS terpotong.");
        var value = (_data[byteIndex] >> (7 - (_bit & 7))) & 1;
        _bit++;
        return value;
    }

    public int ReadBits(int count)
    {
        var value = 0;
        for (var i = 0; i < count; i++) value = (value << 1) | ReadBit();
        return value;
    }

    public uint ReadUe()
    {
        var zeros = 0;
        while (ReadBit() == 0)
        {
            if (++zeros > 31) throw new FormatException("Exp-Golomb tidak valid.");
        }
        if (zeros == 0) return 0;
        return (uint)((1L << zeros) - 1 + ReadBits(zeros));
    }

    public int ReadSe()
    {
        var k = ReadUe();
        var magnitude = (int)((k + 1) >> 1);
        return (k & 1) == 1 ? magnitude : -magnitude;
    }
}
