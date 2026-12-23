using System.Buffers.Binary;
using System.Text;

namespace PhotoSorter.Core;

/// <summary>MOV/MP4 의 moov/mvhd 에서 재생 길이를 읽는다. (duration ÷ timescale)</summary>
public static class VideoDuration
{
    /// <returns>초 단위 길이. 읽지 못했거나, 0 이거나, 파일이 중간에 잘렸으면 null.</returns>
    public static double? ReadSeconds(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (FindBox(file, 0, file.Length, "moov") is not { } moov) return null;
            if (FindBox(file, moov.Start, moov.End, "mvhd") is not { } mvhd) return null;

            var data = new byte[Math.Min(32, mvhd.End - mvhd.Start)];
            file.Position = mvhd.Start;
            file.ReadExactly(data);

            // version 1 은 시각과 길이가 64비트
            bool wide = data[0] == 1;
            uint scale = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(wide ? 20 : 12));
            ulong length = wide
                ? BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(24))
                : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16));
            bool unknown = length == (wide ? ulong.MaxValue : uint.MaxValue);
            return scale == 0 || length == 0 || unknown ? null : (double)length / scale;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>범위 안의 박스를 끝까지 확인하며 찾는다. 크기가 범위를 벗어나는 박스가 있으면 손상으로 본다.</summary>
    private static (long Start, long End)? FindBox(FileStream file, long start, long end, string type)
    {
        (long, long)? found = null;
        var header = new byte[16];
        for (long pos = start; end - pos >= 8;)
        {
            file.Position = pos;
            file.ReadExactly(header, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            int headerSize = 8;
            if (size == 1)
            {
                file.ReadExactly(header, 8, 8);
                size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = end - pos; // 끝까지
            }
            if (size < headerSize || size > end - pos) return null;

            if (found is null && Encoding.Latin1.GetString(header, 4, 4) == type)
                found = (pos + headerSize, pos + size);
            pos += size;
        }
        return found;
    }
}
