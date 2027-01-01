namespace Kantan;

public record TrackList(string Album, string Artist, string[] Titles)
{
    public static TrackList? Parse(string text,int count)
    {
        if (text.Length>32000 || count is <1 or >99) return null;
        var lines=text.TrimStart('\uFEFF').Split(['\n','\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string title="",artist="";
        if (lines.Length==count+2 && lines[0].StartsWith("アルバム名：") && lines[1].StartsWith("アーティスト："))
        {
            title=lines[0]["アルバム名：".Length..].Trim();
            artist=lines[1]["アーティスト：".Length..].Trim();
            lines=lines[2..];
        }
        return lines.Length==count ? new TrackList(title,artist,lines) : null;
    }
}
