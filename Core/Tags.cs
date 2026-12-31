using System.Buffers.Binary;
using System.Text;

namespace Kantan;

public static class Tags
{
    // ID3v2.3: big-endian frame sizes, sync-safe tag size, UTF-16 with BOM.
    public static byte[] Build(Album album, int index)
    {
        var song = album.Songs[index];
        using var data = new MemoryStream();
        void Frame(string key, byte[] payload)
        {
            data.Write(Encoding.ASCII.GetBytes(key));
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
            data.Write(length);
            data.Write([0, 0]);
            data.Write(payload);
        }
        void Text(string key, string value)
        {
            if (value.Length != 0) Frame(key, [1,255,254,..Encoding.Unicode.GetBytes(value)]);
        }
        Text("TIT2", song.Title);
        Text("TPE1", song.Artist);
        Text("TPE2", album.Artist);
        Text("TALB", album.Title);
        Text("TRCK", $"{index+1}/{album.Songs.Length}");
        Text("TPOS", $"{album.Number}/{album.Total}");
        if (album.Art is { Length: > 0 } art)
        {
            string mime = art[0] == 137 ? "image/png" : "image/jpeg";
            Frame("APIC", [0,..Encoding.ASCII.GetBytes(mime),0,3,0,..art]);
        }
        var result = new byte[data.Length+10];
        "ID3"u8.CopyTo(result);
        result[3] = 3;
        for (int i=0; i<4; i++) result[9-i] = (byte)((data.Length >> (7*i)) & 127);
        data.ToArray().CopyTo(result,10);
        return result;
    }

    public static void Save(string encoded, string path, Album album, int index)
    {
        using var input = File.OpenRead(encoded);
        Span<byte> header = stackalloc byte[10];
        input.ReadExactly(header);
        long start = 0;
        if (header[..3].SequenceEqual("ID3"u8))
        {
            start = 10 + (header[6]<<21) + (header[7]<<14) + (header[8]<<7) + header[9];
            if (header[3] == 4 && (header[5]&16)!=0) start += 10;
        }
        input.Position = start;
        if (input.ReadByte()!=255 || (input.ReadByte() & 0xe0)!=0xe0 || input.Length - start < 128)
            throw new InvalidDataException("MP3を作成できませんでした。");
        input.Position = start;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                output.Write(Build(album,index));
                input.CopyTo(output);
            }
            File.Move(temp, path, false);
        }
        finally { File.Delete(temp); }
    }
}
