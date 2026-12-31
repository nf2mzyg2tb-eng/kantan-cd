using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Kantan;

internal sealed class ReadError(string message) : IOException(message);
internal sealed class MediaChanged() : IOException("CDが変わりました。もう一度入れてください。");

internal sealed class Drive : IDisposable
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[]? input, int size,
        [Out] byte[]? output, int capacity, out int read, IntPtr async);
    private readonly SafeFileHandle handle;
    private readonly string drive;
    public Drive(string name)
    {
        drive = name;
        handle = CreateFile(@"\\.\" + name[..2], 0x80000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Dispose() => handle.Dispose();
    public Disc ReadToc()
    {
        byte[] toc = new byte[804];
        if (!DeviceIoControl(handle, 0x24000, null, 0, toc, toc.Length, out int n, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return Disc.Parse(drive, toc.AsSpan(0,n));
    }
    public static (Disc? Cd,string? Error) Scan()
    {
        var drives = DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.CDRom).ToArray();
        string? err = drives.Length == 0 ? "CDドライブを接続してください" : null;
        foreach (var d in drives)
        {
            try
            {
                using var reader = new Drive(d.Name);
                return (reader.ReadToc(),null);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 21 or 1112 or 1167) { }
            catch (InvalidDataException ex) { err = ex.Message; }
            catch (Win32Exception) { err = "CDを確認できません。ドライブを確認してください。"; }
        }
        return (null,err);
    }

    public static bool Eject(Disc cd)
    {
        try
        {
            using var d = new Drive(cd.Drive);
            if (d.ReadToc().Id != cd.Id) return false;
            return DeviceIoControl(d.handle, 0x2d4808, null, 0, null, 0, out _, IntPtr.Zero);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException) { return false; }
    }

    public void Verify(Disc expected)
    {
        try { if (ReadToc().Id != expected.Id) throw new MediaChanged(); }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException) { throw new MediaChanged(); }
    }

    public bool Sectors(int lba, int count, byte[] buffer)
    {
        // RAW_READ_INFO uses 2048-byte disk offsets but returns 2352 bytes per CDDA sector.
        byte[] request = new byte[16];
        BitConverter.TryWriteBytes(request.AsSpan(0), lba * 2048L);
        BitConverter.TryWriteBytes(request.AsSpan(8), count);
        BitConverter.TryWriteBytes(request.AsSpan(12), 2);
        int size = count * 2352;
        return DeviceIoControl(handle, 0x2403e, request, 16, buffer, size, out int got, IntPtr.Zero) && got == size;
    }
}

internal sealed class TrackSource(Drive drive, Disc cd, int track, Action<double> progress,
    CancellationToken token) : IWaveProvider
{
    public WaveFormat WaveFormat { get; } = new(44100,16,2);
    private int sector = cd.Frames[track] - 150;
    private readonly int end = cd.Frames[track+1] - 150;
    private readonly byte[] block = new byte[2352*16];
    private int pos, valid, lastPercentage = -1;
    public int Read(byte[] data, int offset, int count)
    {
        int written = 0;
        while (written < count)
        {
            token.ThrowIfCancellationRequested();
            if (pos == valid)
            {
                if (sector == end) break;
                int batch = Math.Min(16,end-sector);
                if (!drive.Sectors(sector,batch,block))
                {
                    batch = 1;
                    drive.Verify(cd);
                    if (!drive.Sectors(sector,1,block) && !drive.Sectors(sector,1,block))
                        throw new ReadError("曲を読み取れませんでした。");
                }
                pos=0;
                valid=batch*2352;
                sector+=batch;
                double part = 1 - (double)(end-sector)/cd.Length(track);
                if ((int)(part*100) != lastPercentage)
                {
                    lastPercentage=(int)(part*100);
                    progress(part);
                }
            }
            int n = Math.Min(count-written,valid-pos);
            Buffer.BlockCopy(block,pos,data,offset+written,n);
            written+=n;
            pos+=n;
        }
        return written;
    }
}

internal static class Importer
{
    public static void Encode(IWaveProvider source, Album album, int i, string folder, Action check)
    {
        string temp = Path.Combine(Path.GetTempPath(), $"kc-{Guid.NewGuid():N}.mp3");
        try
        {
            MediaFoundationEncoder.EncodeToMp3(source,temp,320000);
            check();
            Tags.Save(temp,Path.Combine(folder,album.FileName(i)),album,i);
        }
        finally { File.Delete(temp); }
    }

    public static List<int> Import(Disc cd, Album album, string folder, int[] tracks,
        IProgress<(int Index,double Ratio)> progress, CancellationToken token)
    {
        using var drive = new Drive(cd.Drive);
        drive.Verify(cd);
        Directory.CreateDirectory(folder);
        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("別のフォルダを指定してください。");
        List<int> failures=[];
        int completed=0;
        foreach (int i in tracks)
        {
            token.ThrowIfCancellationRequested();
            drive.Verify(cd);
            var source=new TrackSource(drive,cd,i,
                part=>progress.Report((i,(completed + part * .98) / tracks.Length)),token);
            try { Encode(source,album,i,folder,()=>{token.ThrowIfCancellationRequested();drive.Verify(cd);}); }
            catch (ReadError) { failures.Add(i); }
            completed++;
        }
        return failures;
    }
}
