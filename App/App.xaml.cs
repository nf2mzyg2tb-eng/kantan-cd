using System.Windows;
using NAudio.Wave;

namespace Kantan;

public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool smoke = e.Args.Contains("--smoke-test");
        if (!smoke)
        {
            instance = new Mutex(true, @"Local\KantanCD-2026", out bool owner);
            if (!owner) { Shutdown(); return; }
        }
        var window = new MainWindow(smoke || e.Args.Contains("--demo"));
        window.Show();
        if (smoke) _ = Smoke(window);
    }

    async Task Smoke(MainWindow window)
    {
        string dir = Path.Combine(Path.GetTempPath(), "kc-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            await window.Exercise();
            Directory.CreateDirectory(dir);
            await Task.Run(() =>
            {
                using var pcm = new RawSourceWaveStream(new MemoryStream(new byte[176400*2]), new WaveFormat(44100,16,2));
                var album = new Album("動作確認","テスト",[new Song("試験曲","テスト")]);
                Importer.Encode(pcm, album, 0, dir, ()=>{});
                using var file = File.OpenRead(Path.Combine(dir,album.FileName(0)));
                file.Position = Tags.Build(album,0).Length;
                var frame = Mp3Frame.LoadFromStream(file);
                if (frame == null || frame.SampleRate != 44100 || frame.BitRate != 320000 || file.Length < 75000)
                    throw new InvalidDataException("MP3 output failed verification.");
            });
            Shutdown(0);
        }
        catch(Exception ex)
        {
            File.WriteAllText("smoke-error.txt",ex.ToString());
            Shutdown(1);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir,true);
        }
    }
}
