using System.Text;
using System.Text.Json;
using Kantan;

static void Check(bool ok, string title)
{
    if (!ok) throw new Exception(title);
    Console.WriteLine("PASS " + title);
}

// Public example at https://musicbrainz.org/doc/Disc_ID_Calculation
int[] frames = [150,15363,32314,46592,63414,80489,95462];
byte[] toc = new byte[4 + 8*frames.Length];
toc[2] = 1;
toc[3] = 6;
for(int i=0;i<frames.Length;i++)
{
    toc[9+8*i]=(byte)(frames[i]/4500);
    toc[10+8*i]=(byte)(frames[i]/75%60);
    toc[11+8*i]=(byte)(frames[i]%75);
}
var disc = Disc.Parse("D:",toc);
Check(disc.Id=="49HHV7Eb8UKF3aQiNmu1GR8vKTY-","MusicBrainz Disc ID");
Check(disc.Count==6 && disc.Length(0)==15213,"TOC");
toc[5]=4;
try {Disc.Parse("D:",toc);throw new Exception("accepted data");}
catch(InvalidDataException){Console.WriteLine("PASS data excluded");}
if (args.Length>0)
{
    using var data=JsonDocument.Parse(File.ReadAllText(args[0]));
    var results=Catalog.Parse(data.RootElement,disc,true);
    Check(results[0].Songs.Length==6 && results[0].Songs[0].Title=="Rysperdal Gstp","MusicBrainz response");
}
using var fixture=JsonDocument.Parse("""
{"releases":[{"id":"e8abe970-d9c7-4ad7-a1cc-4e72ac997c23","title":"波","artist-credit":[{"name":"海"}],
"media":[{"position":1,"discs":[],"tracks":[]},{"position":2,"discs":[{"id":"49HHV7Eb8UKF3aQiNmu1GR8vKTY-"}],
"tracks":[{"title":"朝"},{"title":"風"},{"title":"船"},{"title":"夏"},{"title":"昼"},{"title":"光","artist-credit":[{"name":"空"}]}]}]}]}
""");
var second = Catalog.Parse(fixture.RootElement,disc,true).Single();
Check(second.Number==2 && second.Total==2 && second.Songs[5].Artist=="空" && second.Songs[1].Artist=="海","disc & artist credits");
var album=second with {Total=1,Number=1,Art=[255,216,255]};
Check(second.FileName(0)=="2-01_朝.mp3" && album.FileName(1)=="02_風.mp3","file order");
Check(Names.Safe("A/B:C?")=="A_B_C_" && Names.Safe("CON.txt")=="_CON.txt" && Names.Safe("..")=="アルバム","Windows paths");
var tag=Tags.Build(album,1);
Check(tag[3]==3 && tag.AsSpan().StartsWith("ID3"u8) && Encoding.Latin1.GetString(tag).Contains("APIC") &&
    tag.AsSpan().IndexOf(Encoding.Unicode.GetBytes("風"))>=0 && (tag[8]*128+tag[9]+10)==tag.Length,"ID3 artwork and UTF-16");
string folder=Directory.CreateTempSubdirectory("kc-test-").FullName;
try
{
    var db=new Library(folder,Path.Combine(folder,"history.json"));
    var first=second with {Number=1};
    var initial=db.Plan(disc,first);
    Check(!initial.Duplicate,"new disc");
    Directory.CreateDirectory(initial.Path);
    db.Remember(disc,first,initial.Path);
    var different=new Disc("D:",[150,400,800,1000,1250,1500,2000]);
    Check(db.Plan(different,second)==initial,"two discs share folder");
    var repeated=db.Plan(disc,first);
    Check(repeated.Duplicate && repeated.Path.EndsWith("波 (1)"),"duplicate");
    var tmp=Path.Combine(folder,"raw");
    File.WriteAllBytes(tmp,[255,251,..new byte[512]]);
    var path=Path.Combine(initial.Path,first.FileName(0));
    Tags.Save(tmp,path,first,0);
    var before=File.ReadAllBytes(path);
    try {Tags.Save(tmp,path,first,1);throw new Exception("overwrite");}
    catch(IOException){}
    Check(before.SequenceEqual(File.ReadAllBytes(path)) && !Directory.EnumerateFiles(initial.Path,"*.part").Any(),"never overwrite");
}
finally {Directory.Delete(folder,true);}

var cd2 = new Disc("D:",[150,15150,30150]);
using var nearby=JsonDocument.Parse("""
{"releases":[{"id":"e8abe970-d9c7-4ad7-a1cc-4e72ac997c23","title":"空",
"media":[{"position":1,"tracks":[{"title":"上","length":200000},{"title":"下","length":201000}]}]}]}
""");
Check(Catalog.FromDisc(nearby.RootElement,cd2).Single().Review,"similar CD requires confirmation");
Check(Catalog.FromDisc(nearby.RootElement,new Disc("D:",[150,5000,30150])).Count==0,"reject unrelated durations");
Check(!Catalog.FromDisc(fixture.RootElement,disc).Single().Review,"direct Disc ID match");
using var storeSearch=JsonDocument.Parse("""
{"results":[{"collectionId":91,"collectionType":"Album","collectionName":"海と空","artistName":"夏","trackCount":1},
{"collectionId":92,"collectionType":"Album","collectionName":"海と空","artistName":"夏","trackCount":2},
{"collectionId":93,"collectionType":"Album","collectionName":"別作品","artistName":"春","trackCount":2}]}
""");
Check(JapanCatalog.Candidates(storeSearch.RootElement,"海と空",2).Single()==92,"ignore wrong counts and irrelevant albums");
Check(JapanCatalog.Candidates(storeSearch.RootElement,"夏",2).Single()==92,"Japanese artist query");
using var storeSongs=JsonDocument.Parse("""
{"results":[{"collectionId":92,"wrapperType":"collection","collectionName":"海と空","artistName":"夏","trackCount":2},
{"collectionId":92,"kind":"song","discNumber":1,"discCount":1,"trackNumber":2,"trackName":"雲","trackTimeMillis":199000},
{"collectionId":92,"kind":"song","discNumber":1,"discCount":1,"trackNumber":1,"trackName":"波","trackTimeMillis":200000}]}
""");
var found=JapanCatalog.Albums(storeSongs.RootElement,92,cd2).Single();
Check(found.Songs[0]==new Song("波","夏") && found.FileName(1)=="02_雲.mp3","store track order and artist fallback");
Check(JapanCatalog.Albums(storeSongs.RootElement,92,disc).Count==0,"reject incomplete digital edition");
Check(TrackList.Parse("\uFEFFアルバム名：春\r\nアーティスト：花\r\n花見\r\n桜\r\n",2)?.Titles[1]=="桜","paste album & tracks");
Check(TrackList.Parse("A\nB",2)?.Titles[0]=="A" && TrackList.Parse("A\nB",3)==null,"paste count validation");
