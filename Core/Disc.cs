using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kantan;

public record Disc(string Drive, int[] Frames)
{
    // Absolute CD frames (75 per second), including the 150 frame lead-in and final lead-out.
    public int Count => Frames.Length - 1;
    public int Length(int i) => Frames[i + 1] - Frames[i];
    public string Id
    {
        get
        {
            var input = new StringBuilder($"01{Count:X2}{Frames[^1]:X8}");
            for (int i = 0; i < 99; i++) input.Append((i < Count ? Frames[i] : 0).ToString("X8"));
            return Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(input.ToString())))
                .Replace('+', '.').Replace('/', '_').Replace('=', '-');
        }
    }

    public static Disc Parse(string drive, ReadOnlySpan<byte> toc)
    {
        if (toc.Length < 12 || toc[2] != 1 || toc[3] is < 1 or > 99 || toc.Length < 4 + 8 * (toc[3] + 1))
            throw new InvalidDataException("CDの曲数を確認できませんでした。");
        List<int> frames = [];
        for (int i = 0; i <= toc[3]; i++)
        {
            var entry = toc.Slice(4 + i * 8, 8);
            bool data = i < toc[3] && (entry[1] & 4) != 0;
            if (data && i == 0) throw new InvalidDataException("音楽CDを入れてください。");
            int offset = (entry[5] * 60 + entry[6]) * 75 + entry[7];
            if (data) offset -= 11400; // CD Extra session gap
            if (offset < 150 || (i > 0 && offset <= frames[^1]) || entry[6] >= 60 || entry[7] >= 75)
                throw new InvalidDataException("このCDの曲順を読み取れません。");
            frames.Add(offset);
            if (data) break;
        }
        return new Disc(drive, frames.ToArray());
    }
}

public record Song(string Title, string Artist);
public record Album(string Title, string Artist, Song[] Songs, int Number = 1, int Total = 1,
    string Release = "", string Edition = "", byte[]? Art = null, bool Review = false)
{
    public string FileName(int i)
    {
        string prefix = Total > 1 ? Number.ToString(Total >= 10 ? "D2" : "D1") + "-" : "";
        return $"{prefix}{i+1:00}_{Names.Safe(Songs[i].Title)}.mp3";
    }
}

public static class Names
{
    public static string Safe(string raw)
    {
        string s = Regex.Replace(raw, @"[<>:""/\\|?*\x00-\x1F]", "_").Trim().TrimEnd('.', ' ');
        if (s.Length > 76) s = s[..(char.IsHighSurrogate(s[75]) ? 75 : 76)].TrimEnd('.', ' ');
        if (s.Length == 0) return "アルバム";
        if (Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)", RegexOptions.IgnoreCase))
            return "_" + s;
        return s;
    }
}

// The history is per Windows user. Only previously created, existing album directories are reused.
public sealed class Library(string root, string index)
{
    private Dictionary<string, string> Read()
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(index)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { return new(); }
    }

    public (string Path, bool Duplicate) Plan(Disc cd, Album album)
    {
        var map = Read();
        string? Known(string key)
        {
            if (!map.TryGetValue(key, out var name) || string.IsNullOrWhiteSpace(name) ||
                name != Path.GetFileName(name) || name is "." or "..") return null;
            var path = Path.Combine(root, name);
            return Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ? path : null;
        }
        bool duplicate = Known(cd.Id) != null;
        string stem = Path.Combine(root, Names.Safe(album.Title));
        if (!duplicate && album.Total > 1 && album.Release.Length > 0 && Known("album:" + album.Release) is string set)
        {
            var prefix = album.FileName(0).Split('-')[0] + "-";
            if (!Directory.EnumerateFiles(set, prefix + "*.mp3").Any()) return (set, false);
            duplicate = true;
        }
        string path = stem;
        for (int n = 1; Directory.Exists(path) || File.Exists(path); n++)
        {
            if (n == 1 && Directory.Exists(path) && Enumerable.Range(0, cd.Count)
                .Any(i => File.Exists(Path.Combine(path, album.FileName(i))))) duplicate = true;
            path = stem + $" ({n})";
        }
        return (path, duplicate);
    }

    public void Remember(Disc disc, Album album, string path)
    {
        var map = Read();
        map[disc.Id] = Path.GetFileName(path);
        if (album.Total > 1 && album.Release.Length > 0) map["album:" + album.Release] = Path.GetFileName(path);
        Directory.CreateDirectory(Path.GetDirectoryName(index)!);
        File.WriteAllText(index + ".tmp", System.Text.Json.JsonSerializer.Serialize(map));
        File.Move(index + ".tmp", index, true);
    }
}
