using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kantan;

// A typed query can match a digital edition. Only use text metadata, never the
// store's artwork or previews, and let the user confirm before applying it.
public static class JapanCatalog
{
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly Queue<DateTime> Calls = new();
    private static async Task<JsonDocument> Request(HttpClient client,string path,CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            var now = DateTime.UtcNow;
            while (Calls.TryPeek(out var t) && t <= now.AddMinutes(-1)) Calls.Dequeue();
            if (Calls.Count >= 18) throw new HttpRequestException("検索が混み合っています。");
            Calls.Enqueue(now);
        }
        finally { Gate.Release(); }
        var bytes = await client.GetByteArrayAsync("https://itunes.apple.com/" + path, token);
        return JsonDocument.Parse(bytes);
    }

    static string Text(JsonElement row,string key) =>
        row.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()! : "";
    static long Number(JsonElement row,string key) =>
        row.TryGetProperty(key,out var value) && value.ValueKind==JsonValueKind.Number && value.TryGetInt64(out var n) ? n : 0;
    static IEnumerable<JsonElement> Rows(JsonElement root) =>
        root.GetProperty("results").EnumerateArray().Where(row=>row.ValueKind==JsonValueKind.Object);
    static string Key(string s) => Regex.Replace(s.Normalize(NormalizationForm.FormKC).ToUpperInvariant(),@"[^\p{L}\p{M}\p{N}]+","");

    public static IEnumerable<long> Candidates(JsonElement root,string input,int count)
    {
        var words = input.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
                         .Select(Key).Where(x=>x.Length>0).ToArray();
        if (words.Length==0) return [];
        return Rows(root).Where(x=>Text(x,"collectionType")=="Album" && Number(x,"trackCount")>=count)
            .Where(x=>{
                string key=Key(Text(x,"artistName")+Text(x,"collectionName"));
                return words.All(w=>key.Contains(w,StringComparison.Ordinal));
            })
            .OrderByDescending(x=>Number(x,"trackCount")==count)
            .ThenByDescending(x=>Key(Text(x,"collectionName")).StartsWith(Key(input),StringComparison.Ordinal))
            .Select(x=>Number(x,"collectionId")).Where(x=>x>0).Distinct().Take(3);
    }

    public static List<Album> Albums(JsonElement root,long id,Disc cd)
    {
        var rows=Rows(root).Where(x=>Number(x,"collectionId")==id).ToArray();
        var header=rows.FirstOrDefault(x=>Text(x,"wrapperType")=="collection");
        if (header.ValueKind!=JsonValueKind.Object || Text(header,"collectionName")=="") return [];
        List<Album> albums=[];
        var songs=rows.Where(x=>Text(x,"kind")=="song");
        foreach (var group in songs.GroupBy(x=>Number(x,"discNumber")))
        {
            var tracks=group.OrderBy(x=>Number(x,"trackNumber")).ToArray();
            if(tracks.Length!=cd.Count || group.Key is <1 or >99) continue;
            long total=Number(tracks[0],"discCount");
            if(total<group.Key || total>99 || tracks.Where((t,i)=>Number(t,"trackNumber")!=i+1 ||
                string.IsNullOrWhiteSpace(Text(t,"trackName")) || Number(t,"discCount")!=total).Any()) continue;
            if(total==1 && Number(header,"trackCount")!=tracks.Length)continue;
            var artist=Text(header,"artistName");
            var titles=tracks.Select(t=>new Song(Text(t,"trackName"),Text(t,"artistName") is { Length:>0 } a?a:artist)).ToArray();
            bool similar=tracks.Select((t,i)=>Math.Abs(Number(t,"trackTimeMillis")/1000.0 - cd.Length(i)/75.0)<=4).All(x=>x);
            string detail=$"配信版 · 全{tracks.Length}曲" + (total>1?$" · {group.Key}枚目":"")
                + (similar?"":"　曲の長さに違いあり");
            albums.Add(new(Text(header,"collectionName"),artist,titles,(int)group.Key,(int)total,
                "itunes:"+id.ToString(CultureInfo.InvariantCulture),detail));
        }
        return albums;
    }

    public static async Task<List<Album>> Find(HttpClient client,Disc cd,string query,CancellationToken token)
    {
        string term=Uri.EscapeDataString(query.Normalize(NormalizationForm.FormKC).Trim());
        using var search=await Request(client,$"search?country=JP&lang=ja_jp&term={term}&entity=album&limit=20",token);
        List<Album> results=[];
        foreach(long id in Candidates(search.RootElement,query,cd.Count))
        {
            try
            {
                using var data=await Request(client,$"lookup?id={id}&entity=song&country=JP&lang=ja_jp&limit=200",token);
                results.AddRange(Albums(data.RootElement,id,cd));
            }
            catch(HttpRequestException) when(results.Count>0){break;}
        }
        return results;
    }
}
