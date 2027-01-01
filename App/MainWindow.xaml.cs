using System.Net.Http;
using System.Diagnostics;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Automation;
using System.ComponentModel;
using System.Text.Json;

namespace Kantan;

public partial class MainWindow : Window
{
    readonly DispatcherTimer poll = new() { Interval = TimeSpan.FromSeconds(1.6) };
    readonly Library library = new(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KantanCD","history.json"));
    readonly Catalog catalog = new();
    readonly bool demo;
    readonly BitmapImage icon = Bitmap(new Uri("pack://application:,,,/Disc.png"),320);
    readonly List<TextBlock> titles = [];
    CancellationTokenSource session = new();
    Disc? disc;
    Album? album;
    bool scanning, ripping, closed, pendingClose, ejected;
    string? notice;
    int serial;
    static Brush Hex(string color) => (Brush)new BrushConverter().ConvertFromString(color)!;
    static readonly Brush Ink=Hex("#392853"), Muted=Hex("#66547C"), Purple=Hex("#7141C3");

    public MainWindow(bool demo)
    {
        InitializeComponent();
        this.demo=demo;
        if (demo) Title += "　体験版";
        poll.Tick += async (_,_)=>await Scan();
        Loaded += async (_,_)=>{
            if (demo) Demo();
            else { Waiting(); poll.Start(); await Scan(); }
        };
        Closing += (_,e)=>{
            if (!ripping || pendingClose) return;
            e.Cancel=true;
            if (MessageBox.Show(this,"取り込みを中止しますか？\n保存済みの曲は残ります。","かんたんCD",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            { pendingClose=true;session.Cancel(); }
        };
        Closed += (_,_)=>{closed=true;poll.Stop();session.Cancel();};
    }
    static BitmapImage Bitmap(Uri? uri, int size, byte[]? bytes=null)
    {
        using var stream=bytes==null?null:new MemoryStream(bytes);
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.DecodePixelWidth=size;
        if (stream==null) image.UriSource=uri; else image.StreamSource=stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    static TextBlock Text(string text, double size=16, Brush? color=null, bool bold=false) =>
        new(){Text=text,FontSize=size,Foreground=color??Ink,FontWeight=bold?FontWeights.Bold:FontWeights.Normal,
            TextWrapping=TextWrapping.Wrap, TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    static Button ActionButton(string text, Action? click, bool secondary=false)
    {
        var b=new Button {Content=Text(text,secondary?16:20,secondary?Purple:Brushes.White,true),
            MaxWidth=310,HorizontalAlignment=HorizontalAlignment.Stretch,MinHeight=secondary?46:58};
        AutomationProperties.SetName(b,text);
        if (secondary) { b.Background=Brushes.White;b.BorderBrush=Hex("#D4C4EE");b.BorderThickness=new Thickness(1); }
        else
        {
            b.Background=new LinearGradientBrush(Color.FromRgb(134,82,201),Color.FromRgb(104,61,202),6);
            b.Effect=new DropShadowEffect{BlurRadius=15,Direction=270,ShadowDepth=5,Opacity=.22,Color=Colors.Indigo};
        }
        if(click!=null)b.Click+=(_,_)=>click();
        return b;
    }
    void Add(FrameworkElement item, double gap=18)
    {
        item.Margin=new Thickness(0,Body.Children.Count==0?0:gap,0,0);
        Body.Children.Add(item);
    }
    void Clear()
    {
        Body.Children.Clear();
        Page.ScrollToTop();
        titles.Clear();
    }
    static Image ImageOf(BitmapSource source,double width)=>new()
    {
        Source=source,Width=width,Height=width,Stretch=Stretch.Uniform,
        Effect=new DropShadowEffect{BlurRadius=16,ShadowDepth=4,Opacity=.2,Color=Colors.Indigo}
    };
    Image DiscImage(double size,bool spin)
    {
        var img=ImageOf(icon,size);
        if (spin && SystemParameters.ClientAreaAnimation)
        {
            img.RenderTransformOrigin=new Point(.5,.5);
            var rotate=new RotateTransform();
            img.RenderTransform=rotate;
            rotate.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(3)){RepeatBehavior=RepeatBehavior.Forever});
        }
        return img;
    }
    FrameworkElement Artwork(Album a,double size,bool spin=false)
    {
        BitmapImage? photo=null;
        try
        {
            if (a.Art is not null) photo=Bitmap(null,420,a.Art);
            else if (demo && a.Release=="demo") photo=Bitmap(new Uri("pack://application:,,,/Cover.jpg"),420);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException) { }
        if(photo==null)return DiscImage(size,spin);
        var box=new Grid{Width=size*1.32,Height=size};
        var cd=DiscImage(size*1.04,spin);
        cd.HorizontalAlignment=HorizontalAlignment.Right;
        box.Children.Add(cd);
        var front=ImageOf(photo,size);
        front.Clip=new RectangleGeometry(new Rect(0,0,size,size),9,9);
        front.HorizontalAlignment=HorizontalAlignment.Left;
        box.Children.Add(front);
        return box;
    }
    void Heading(string text)=>Add(Text(text,26,Ink,true));
    void Waiting(string? message=null)
    {
        Clear();Add(DiscImage(158,false));Heading(message??"CDを入れてください");
    }
    void Demo()
    {
        string[] names=["青い朝","夏のしおり","海沿いの電車","ラムネ色","ひこうき雲","潮風の帰り道","八月の花火","また、来年"];
        int[] seconds=[208,252,231,186,260,227,243,215];
        var f=new List<int>{150};
        foreach(int length in seconds)f.Add(f[^1]+length*75);
        disc=new Disc("demo",f.ToArray());
        album=new Album("夏のしおり","ソラミチ",names.Select(n=>new Song(n,"ソラミチ")).ToArray(),Release:"demo");
        Ready();
    }

    async Task Scan()
    {
        if (ripping||scanning||closed) return;
        scanning=true;
        int stamp=serial;
        try
        {
            var result=await Task.Run(Drive.Scan);
            if(ripping||closed||stamp!=serial)return;
            if (result.Cd==null)
            {
                if (disc==null && result.Error==notice)return;
                notice=result.Error;
                session.Cancel();disc=null;album=null;
                if (!ejected)Waiting(notice);
                return;
            }
            if (disc?.Id==result.Cd.Id && disc.Drive==result.Cd.Drive)return;
            session.Cancel();
            session=new CancellationTokenSource();
            notice=null;ejected=false;disc=result.Cd;album=null;
            _=Find(null);
        }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { if(disc==null)Waiting("ドライブを確認してください"); }
        finally{scanning=false;}
    }
    async Task Find(string? query)
    {
        if (disc is not Disc cd) return;
        var token=session.Token;
        Clear();Add(DiscImage(145,true));Heading("曲名を探しています…");
        try
        {
            var results=await catalog.Find(cd,query,token);
            token.ThrowIfCancellationRequested();
            if(results.Count==0){ Search(query); return; }
            if(results.Count==1 && query==null && !results[0].Review)
            {
                var match=results[0];
                var bytes=await Catalog.Cover(match,token);
                token.ThrowIfCancellationRequested();
                Choose(match with{Art=bytes});
            }
            else Choices(results,token);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){ }
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        { if(!token.IsCancellationRequested)Search(query,true); }
    }
    void Search(string? previous,bool offline=false)
    {
        Clear();
        Heading(offline?"CD情報に接続できませんでした":previous==null?"曲名が見つかりませんでした":"一致するCDがありません");
        var entry=Entry("アルバム名・アーティスト名",previous??"");
        Add(Text($"全{disc?.Count}曲　｜　検索先　MusicBrainz・iTunes Store",13,Muted),9);
        var search=ActionButton("探す",()=>{if(entry.Text.Trim()!="")_=Find(entry.Text.Trim());});
        search.IsDefault=true;Add(search);
        Add(ActionButton("自分で曲名を入力する",()=>Manual(entry.Text.Trim()),true));
        entry.Focus();
    }
    TextBox Entry(string label,string value="")
    {
        var line=Text(label,14,Muted);
        line.MaxWidth=385;line.TextAlignment=TextAlignment.Left;Add(line,4);
        var field=new TextBox{Text=value,MaxWidth=385};
        AutomationProperties.SetName(field,label);
        Add(field,4);
        return field;
    }
    void Manual(string title)
    {
        if(disc==null)return;
        Clear();Heading("曲名を入力してください");
        var name=Entry("アルバム名",title);
        var artist=Entry("アーティスト名");
        var paste=ActionButton("曲名をまとめて貼り付け",null,true);
        Add(paste,12);
        var tracks=Enumerable.Range(1,disc.Count).Select(i=>Entry($"{i:00}　曲名")).ToArray();
        paste.Click+=(_,_)=>{
            try
            {
                var pasted=TrackList.Parse(Clipboard.GetText(),tracks.Length);
                if(pasted==null)
                {
                    MessageBox.Show(this,$"曲名を1行に1曲ずつ、{tracks.Length}曲分コピーしてください。","かんたんCD");
                    return;
                }
                if(tracks.Any(t=>t.Text.Length>0) && MessageBox.Show(this,"入力した曲名を置き換えますか？","かんたんCD",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                if(pasted.Album!="")name.Text=pasted.Album;
                if(pasted.Artist!="")artist.Text=pasted.Artist;
                for(int i=0;i<tracks.Length;i++)tracks[i].Text=pasted.Titles[i];
            }
            catch(System.Runtime.InteropServices.COMException)
            { MessageBox.Show(this,"もう一度コピーしてからお試しください。","かんたんCD"); }
        };
        Add(ActionButton("入力を終える",()=>{
            var missing=tracks.Prepend(name).FirstOrDefault(t=>string.IsNullOrWhiteSpace(t.Text));
            if(missing!=null){missing.Focus();missing.BringIntoView();return;}
            string who=artist.Text.Trim();
            Choose(new Album(name.Text.Trim(),who,tracks.Select(t=>new Song(t.Text.Trim(),who)).ToArray()));
        }));
        Add(ActionButton("検索に戻る",()=>Search(title),true));
    }
    void Choices(List<Album> list,CancellationToken token)
    {
        Clear();Heading(list.Count==1?"このアルバムですか？":"どちらのCDですか？");
        var tiles=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Center,MaxWidth=470};
        foreach(var record in list)
        {
            Album choice=record;
            var panel=new StackPanel{Width=174};
            panel.Children.Add(Artwork(choice,122));
            panel.Children.Add(Text(choice.Title,17,Ink,true));
            panel.Children.Add(Text(choice.Artist,14,Muted));
            panel.Children.Add(Text(choice.Edition,13,Muted));
            var tile=ActionButton(choice.Title,()=>Choose(choice with { Review=true }),true);
            tile.Content=panel;tile.Margin=new Thickness(6);
            tiles.Children.Add(tile);
            _=LoadArt();
            async Task LoadArt()
            {
                var bytes=await Catalog.Cover(record,token);
                if(token.IsCancellationRequested||bytes==null||!Body.Children.Contains(tiles))return;
                choice=record with{Art=bytes};
                panel.Children.RemoveAt(0);panel.Children.Insert(0,Artwork(choice,122));
            }
        }
        Add(tiles);Add(ActionButton(list.Count==1?"もう一度探す":"この中にはない",()=>Search(null),true));
    }
    void Choose(Album choice)
    {
        album=choice;
        Ready();
    }
    void Ready()
    {
        ShowAlbum(false);
        Add(ActionButton("↓　取り込む",Begin),28);
        Add(Text("保存先　デスクトップ",14,Muted),14);
        if(album?.Review==true) Add(ActionButton("別のアルバムを探す",()=>Search(null),true),11);
    }
    void ShowAlbum(bool spin)
    {
        Clear();
        if(album is not Album a || disc is not Disc cd)return;
        var view=new Grid();
        view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(46,GridUnitType.Star)});
        view.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(54,GridUnitType.Star)});
        var left=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,18,0)};
        var cover=new Viewbox{MaxWidth=226,StretchDirection=StretchDirection.DownOnly,Child=Artwork(a,171,spin)};
        left.Children.Add(cover);
        var title=Text(a.Title,26,Ink,true);title.Margin=new Thickness(0,18,0,6);
        left.Children.Add(title);
        var info=new List<string>();
        if(a.Artist!="") info.Add(a.Artist);
        info.Add($"全{cd.Count}曲");
        if(a.Total>1) info.Add($"{a.Number}枚目");
        left.Children.Add(Text(string.Join("　|　",info),15,Muted));
        view.Children.Add(left);
        var rows=new StackPanel();
        for(int i=0;i<cd.Count;i++)
        {
            var row=new DockPanel();
            var num=Text($"{i+1:00}",14,Muted);num.Width=34;DockPanel.SetDock(num,Dock.Left);
            int seconds=(int)Math.Round(cd.Length(i)/75.0);
            var length=Text($"{seconds/60}:{seconds%60:00}",14,Muted);
            length.Width=54;DockPanel.SetDock(length,Dock.Right);
            var song=Text(a.Songs[i].Title,16,Ink,true);
            titles.Add(song);song.TextAlignment=TextAlignment.Left;
            row.Children.Add(num);row.Children.Add(length);row.Children.Add(song);
            rows.Children.Add(new Border { Child=row,Padding=new Thickness(1,8,1,8),
                BorderThickness=new Thickness(0,0,0,i==cd.Count-1?0:1),BorderBrush=Hex("#E1D7F1") });
        }
        var list=new ScrollViewer{Content=rows,MaxHeight=325,VerticalAlignment=VerticalAlignment.Center,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetColumn(list,1);view.Children.Add(list);
        Add(view);
    }
    void Begin()
    {
        if (disc==null||album==null||ripping)return;
        var tracks=Enumerable.Range(0,disc.Count).ToArray();
        if (demo) { _=Rip("",tracks);return; }
        try
        {
            var plan=library.Plan(disc,album);
            if (!plan.Duplicate) { _=Rip(plan.Path,tracks);return; }
            Clear(); Add(Artwork(album,128));Heading("もう一度取り込みますか？");
            Add(Text($"新しいフォルダ「{Path.GetFileName(plan.Path)}」に保存します。",15,Muted));
            var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
            var yes=ActionButton("はい",()=>_=Rip(plan.Path,tracks));
            var no=ActionButton("いいえ",()=>_=ReturnDisc(),true);
            yes.Width=no.Width=148;yes.Margin=new Thickness(0,0,14,0);
            actions.Children.Add(yes);actions.Children.Add(no);Add(actions);
        }
        catch (Exception ex) when(ex is IOException or UnauthorizedAccessException)
        { Problem("保存先を確認できませんでした。",ex); }
    }
    void Problem(string title,Exception ex)
    {
        Clear();Heading(title);Add(Text(ex.Message,15,Muted));
        Add(ActionButton("戻る",Ready,true));
    }
    async Task ReturnDisc()
    {
        if(disc is not Disc cd)return;
        serial++;ripping=true;
        try
        {
            ejected=await Task.Run(()=>Drive.Eject(cd));
            if(ejected)Waiting("次のCDを入れると、自動で読み込みます。");
            else { Waiting("自動で排出できませんでした"); Add(ActionButton("戻る",Ready,true)); }
        }
        finally { ripping=false;if(pendingClose)Close(); }
    }
    async Task Rip(string folder,int[] tracks)
    {
        if (disc is not Disc cd || album is not Album a || ripping)return;
        ripping=true;
        int stamp=++serial;
        var token=session.Token;
        ShowAlbum(true);
        var progressText=Text("取り込み中…",17,Ink,true);
        Add(progressText,24);
        var meter=new ProgressBar{Maximum=100,Height=12,MaxWidth=390,Background=Hex("#E4D9F6"),Foreground=Purple,BorderThickness=new Thickness(0)};
        meter.ClipToBounds=true;
        Add(meter,12);
        var current=Text("",15,Muted);
        Add(current,10);
        int last=-1;
        void Update((int Index,double Ratio) p)
        {
            if(stamp!=serial||!ripping||closed||!Body.Children.Contains(meter))return;
            meter.Value=p.Ratio*100;
            progressText.Text=$"取り込み中…　{(int)meter.Value}%";
            if(last==p.Index)return;
            if(last>=0)titles[last].Foreground=Ink;
            last=p.Index;
            titles[last].Foreground=Purple;
            titles[last].BringIntoView();
            current.Text=$"{last+1}曲目 / {cd.Count}曲　{a.Songs[last].Title}";
        }
        try
        {
            List<int> errors=[];
            if(demo)
            {
                for(int i=0;i<80;i++){Update((i/10,i/80.0));await Task.Delay(75,token);}
            }
            else
            {
                var reporter=new Progress<(int Index,double Ratio)>(Update);
                errors=await Task.Run(()=>Importer.Import(cd,a,folder,tracks,reporter,token),token);
                if(errors.Count<tracks.Length)
                {
                    try {library.Remember(cd,a,folder);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ /* File names still prevent overwrites. */ }
                }
            }
            if(errors.Count>0)
            {
                Clear();Heading($"{errors.Count}曲を読み取れませんでした");
                Add(Text($"{cd.Count-errors.Count}曲を保存しました。",16,Muted));
                foreach(int i in errors)Add(Text($"{i+1:00}　{a.Songs[i].Title}"),6);
                Add(ActionButton("もう一度試す",()=>_=Rip(folder,errors.ToArray())));
                Add(ActionButton("CDを取り出す",()=>_=ReturnDisc(),true));
                return;
            }
            meter.Value=100;
            SystemSounds.Asterisk.Play();
            if(!demo)ejected=await Task.Run(()=>Drive.Eject(cd));
            Clear();
            Add(new Border{Background=Purple,Width=86,Height=86,CornerRadius=new CornerRadius(43),Child=Text("✓",45,Brushes.White)});
            Heading("取り込みが終わりました！");
            Add(Text(demo?"体験版のため、ファイルは保存していません。":$"全{cd.Count}曲をデスクトップに保存しました。",16,Muted),9);
            if(demo){Add(ActionButton("もう一度試す",Demo,true));return;}
            Add(Text(Path.GetFileName(folder),18,Ink,true));
            if(!ejected)Add(Text("CDを自動で排出できませんでした。",15,Muted));
            try { Process.Start(new ProcessStartInfo{FileName=folder,Verb="open",UseShellExecute=true}); }
            catch(Win32Exception){ Add(Text(folder,14,Muted)); }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(MediaChanged ex){Problem("取り込みを中断しました",ex);}
        catch(Exception ex)
        {
            Problem(ex is IOException or UnauthorizedAccessException?"保存先と空き容量を確認してください":
                ex is Win32Exception?"CDドライブを確認してください":"MP3を作成できませんでした",ex);
        }
        finally { ripping=false; if(pendingClose)Close(); }
    }

    internal async Task Exercise()
    {
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        if(titles.Count!=8||disc==null||album==null)throw new InvalidDataException("Initial screen");
        var surface=(FrameworkElement)Content;
        surface.UpdateLayout();
        var pixels=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);
        pixels.Render(surface);
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(pixels));
        using(var file=File.Create("preview.png"))png.Save(file);
        if(titles.Any(t=>t.ActualWidth<120 || t.ActualHeight<12 || !t.IsVisible))
            throw new InvalidOperationException("Track titles are not visible.");
        Search(null);
        if(Body.Children.OfType<Button>().Count()!=2)throw new InvalidOperationException("Search screen");
        Manual("テスト");
        if(Body.Children.OfType<TextBox>().Count()!=10)throw new InvalidOperationException("Manual input");
        Choices([album with{Release="itunes:100",Edition="配信版"}],session.Token);
        if(!Body.Children.OfType<TextBlock>().Any(x=>x.Text.Contains("このアルバム")))throw new InvalidOperationException("Confirm candidate");
        Choices([album,album],session.Token);
        Ready();
        await Rip("",Enumerable.Range(0,8).ToArray());
        if(!Body.Children.OfType<TextBlock>().Any(x=>x.Text.Contains("終わりました")))throw new InvalidDataException("Demo import");
    }
}
