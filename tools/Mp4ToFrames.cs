// Converts an MP4 into intro.zip for the BenQPower no-signal app:
// 0000.jpg, 0001.jpg, ... (one JPEG per frame) plus info.txt with the frame
// rate. The app on the display draws these frames itself instead of using
// Android's video player, so the display's video decoder (which also shows
// HDMI) is never used. Uses Windows' own media stack (Windows.Media.Editing).
//
// Build and run: tools\mp4-to-frames.cmd intro.mp4 bin\intro.zip
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using Windows.Media.Editing;
using Windows.Storage;

internal static class Mp4ToFrames
{
    private static int Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.WriteLine("Usage: Mp4ToFrames <video.mp4> <out.zip> [width=1280] [height=720] [fps=25] [quality=85]");
            return 2;
        }
        try
        {
            int w = args.Length > 2 ? int.Parse(args[2]) : 1280;
            int h = args.Length > 3 ? int.Parse(args[3]) : 720;
            double fps = args.Length > 4 ? double.Parse(args[4], CultureInfo.InvariantCulture) : 25;
            long q = args.Length > 5 ? long.Parse(args[5]) : 85;
            Run(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), w, h, fps, q);
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("Failed: " + (ex.InnerException ?? ex).Message);
            return 1;
        }
    }

    /// <summary>Waits for a WinRT async operation without the .NET awaiter helpers.</summary>
    private static T Wait<T>(Windows.Foundation.IAsyncOperation<T> op)
    {
        while (op.Status == Windows.Foundation.AsyncStatus.Started) System.Threading.Thread.Sleep(5);
        if (op.Status != Windows.Foundation.AsyncStatus.Completed)
            throw new InvalidOperationException("WinRT operation " + op.Status + (op.ErrorCode != null ? ": " + op.ErrorCode.Message : ""));
        return op.GetResults();
    }

    private static void Run(string video, string output, int w, int h, double fps, long quality)
    {
        StorageFile file = Wait(StorageFile.GetFileFromPathAsync(video));
        MediaClip clip = Wait(MediaClip.CreateFromFileAsync(file));
        MediaComposition comp = new MediaComposition();
        comp.Clips.Add(clip);
        double duration = clip.OriginalDuration.TotalSeconds;
        int count = (int)Math.Floor(duration * fps);
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.00} s, {2} frames at {3} fps, {4}x{5}",
            video, duration, count, fps, w, h));

        ImageCodecInfo jpeg = null;
        foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpeg = c;
        EncoderParameters ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);

        if (File.Exists(output)) File.Delete(output);
        using (ZipArchive zip = ZipFile.Open(output, ZipArchiveMode.Create))
        {
            for (int i = 0; i < count; i++)
            {
                TimeSpan t = TimeSpan.FromSeconds((i + 0.5) / fps);
                var ras = Wait(comp.GetThumbnailAsync(t, w, h, VideoFramePrecision.NearestFrame));
                byte[] raw = new byte[(int)ras.Size];
                Windows.Storage.Streams.DataReader dr = new Windows.Storage.Streams.DataReader(ras.GetInputStreamAt(0));
                Wait(dr.LoadAsync((uint)raw.Length));
                dr.ReadBytes(raw);
                using (Stream s = new MemoryStream(raw))
                using (Image img = Image.FromStream(s))
                using (MemoryStream ms = new MemoryStream())
                {
                    img.Save(ms, jpeg, ep);
                    // Stored, not deflated: JPEGs do not shrink and the display reads faster.
                    ZipArchiveEntry e = zip.CreateEntry(i.ToString("D4") + ".jpg", CompressionLevel.NoCompression);
                    using (Stream es = e.Open()) ms.WriteTo(es);
                }
                if (i % 25 == 0) Console.WriteLine("  frame " + i);
            }
            ZipArchiveEntry info = zip.CreateEntry("info.txt", CompressionLevel.NoCompression);
            using (StreamWriter sw = new StreamWriter(info.Open()))
                sw.Write("fps=" + fps.ToString(CultureInfo.InvariantCulture) + "\n");
        }
        Console.WriteLine("Wrote " + output + " (" + new FileInfo(output).Length + " bytes)");
    }
}
