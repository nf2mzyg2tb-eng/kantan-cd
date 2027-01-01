using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kantan;

public sealed class Catalog
{
    private static readonly HttpClient Http = Client();
    private static readonly SemaphoreSlim Rate = new(1);
    private static HttpClient Client()
    {
        var client = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 6 * 1024 * 1024
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KantanCD/0.1.1 ( https://github.com/nf2mzyg2tb-eng/kantan-cd )");
        return client;
    }

    private static async Task<JsonDocument> Request(string path, CancellationToken token)
    {
        await Rate.WaitAsync(token);
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                using var reply = await Http.GetAsync("https://musicbrainz.org/ws/2/" + path + "&fmt=json", token);
                if (reply.StatusCode == HttpStatusCode.NotFound) return JsonDocument.Parse("{}");
                if (attempt == 0 && reply.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
                {
                    var delay = reply.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(3);
                    if (delay <= TimeSpan.FromSeconds(10))
                    {
                        await Task.Delay(TimeSpan.FromSeconds(Math.Max(2,delay.TotalSeconds)),token);
                        continue;
                    }
                }
                reply.EnsureSuccessStatusCode();
                return JsonDocument.Parse(await reply.Content.ReadAsByteArrayAsync(token));
            }
        }
        finally { _ = Task.Delay(1050).ContinueWith(_ => Rate.Release(), TaskScheduler.Default); }
    }

    private static IEnumerable<JsonElement> Items(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.Array ? val.EnumerateArray() : [];
    private static string Get(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var val) ? val.ToString() : "";
    private static string Artist(JsonElement obj) =>
        string.Concat(Items(obj, "artist-credit").Select(a => Get(a, "name") + Get(a,"joinphrase")));

    public static List<Album> Parse(JsonElement root, Disc cd, bool exact)
    {
        List<Album> result = [];
        IEnumerable<JsonElement> releases = root.TryGetProperty("media", out _) ? [root] : Items(root,"releases");
        foreach (var release in releases.OrderByDescending(r => Get(r, "country") == "JP"))
        {
            string title = Get(release, "title"), artist = Artist(release);
            if (!Guid.TryParse(Get(release,"id"), out var id) || title.Length == 0) continue;
            var media = Items(release, "media").ToArray();
            foreach (var m in media)
            {
                if (exact && !Items(m,"discs").Any(d => Get(d, "id") == cd.Id)) continue;
                var tracks = Items(m,"tracks").ToArray();
                if (tracks.Length != cd.Count || !int.TryParse(Get(m,"position"), out int number)) continue;
                List<Song> songs = [];
                foreach (var t in tracks)
                {
                    string name = Get(t, "title"), performer = Artist(t);
                    if (t.TryGetProperty("recording", out var recording))
                    {
                        if (name == "") name = Get(recording,"title");
                        if (performer == "") performer = Artist(recording);
                    }
                    songs.Add(new(name, performer == "" ? artist : performer));
                }
                if (songs.Any(x=>x.Title.Length == 0)) continue;
                string detail = string.Join(" · ", new[] { Get(release,"country"), Get(release,"date"),
                    Get(release,"disambiguation"), media.Length > 1 ? $"{number}枚目" : "" }.Where(x=>x!=""));
                result.Add(new(title, artist, songs.ToArray(), number, Math.Max(number, media.Length), id.ToString(), detail));
            }
        }
        return result;
    }

    public static List<Album> FromDisc(JsonElement root,Disc cd)
    {
        var exact=Parse(root,cd,true);
        if(exact.Count>0)return exact;
        // A TOC similarity search can return unrelated media on the same release.
        // Keep only tracks with plausible durations. Never auto-select this result.
        var possible=Parse(root,cd,false);
        List<Album> candidates=[];
        foreach(var release in Items(root,"releases"))
        foreach(var medium in Items(release,"media"))
        {
            var tracks=Items(medium,"tracks").ToArray();
            if(tracks.Length!=cd.Count || !int.TryParse(Get(medium,"position"),out var position))continue;
            if(tracks.Where((t,i)=>!int.TryParse(Get(t,"length"),out int ms) ||
                Math.Abs(ms - cd.Length(i)*1000.0/75)>4000).Any())continue;
            var album=possible.FirstOrDefault(a=>a.Release==Get(release,"id")&&a.Number==position);
            if(album!=null)candidates.Add(album with { Review=true, Edition="曲の長さが近いCD　"+album.Edition });
        }
        return candidates;
    }

    public async Task<List<Album>> Find(Disc cd, string? title, CancellationToken token)
    {
        if (title == null)
        {
            string toc=string.Join("+",new[]{1,cd.Count,cd.Frames[^1]}.Concat(cd.Frames[..^1]));
            using var response = await Request($"discid/{cd.Id}?inc=recordings+artist-credits&toc={toc}", token);
            return FromDisc(response.RootElement,cd);
        }
        async Task<List<Album>?> TrySource(Func<CancellationToken,Task<List<Album>>> find,int seconds)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
            try { return await find(deadline.Token); }
            catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException
                or InvalidOperationException or KeyNotFoundException)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
        }
        var store=TrySource(t=>JapanCatalog.Find(Http,cd,title,t),10);
        var music=TrySource(t=>FindTitle(cd,title,t),8);
        await Task.WhenAll(music,store);
        if(music.Result==null && store.Result==null) throw new HttpRequestException();
        return [..music.Result??[],..store.Result??[]];
    }

    private static async Task<List<Album>> FindTitle(Disc cd,string title,CancellationToken token)
    {
        var words = Regex.Replace(title, @"[^\p{L}\p{N}\p{M}]+", " ").Trim();
        if (words.Length == 0) return [];
        string query = Uri.EscapeDataString($"release:\"{words}\" AND status:official");
        using var search = await Request($"release?query={query}&limit=30", token);
        List<Album> matches = [];
        var relevant = Items(search.RootElement, "releases")
            .Where(r => Get(r, "track-count") == cd.Count.ToString() ||
                        Items(r,"media").Any(m => Get(m, "track-count") == cd.Count.ToString()))
            .OrderByDescending(r=>Get(r,"country")=="JP").Take(5);
        foreach (var r in relevant)
        {
            if (!Guid.TryParse(Get(r, "id"), out var id)) continue;
            try
            {
                using var info = await Request($"release/{id}?inc=recordings+artist-credits", token);
                matches.AddRange(Parse(info.RootElement, cd, false));
            }
            catch (HttpRequestException) when (matches.Count>0) { break; }
            if (matches.Count>=4) break;
        }
        return matches;
    }

    public static async Task<byte[]?> Cover(Album album, CancellationToken token)
    {
        if (!Guid.TryParse(album.Release, out var id)) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(4500);
            var bytes = await Http.GetByteArrayAsync($"https://coverartarchive.org/release/{id}/front-500", timeout.Token);
            return bytes is [255,216,255,..] or [137,80,78,71,..] ? bytes : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }
}
