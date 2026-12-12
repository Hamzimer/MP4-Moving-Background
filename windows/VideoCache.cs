using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;

internal static class VideoCache
{
    private static readonly SemaphoreSlim EncodeSlot = new SemaphoreSlim(1);
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Moving Background", "PlaybackCache");
    private const long CacheBudget = 512L * 1024 * 1024;

    internal static Task<string> Prepare(string path, CancellationToken cancellation)
    {
        return Task.Run(() => PrepareAsync(path, cancellation), cancellation);
    }

    private static async Task<string> PrepareAsync(string path, CancellationToken cancellation)
    {
        await EncodeSlot.WaitAsync(cancellation).ConfigureAwait(false);
        string pending = null;
        try
        {
            var original = new FileInfo(path);
            if (!original.Exists) return path;
            string name;
            using (var hash = SHA256.Create())
            {
                var signature = FormattableString.Invariant(
                    $"h264-640x360-12-v1|{original.FullName}|{original.Length}|{original.LastWriteTimeUtc.Ticks}");
                name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(signature))).Replace("-", "");
            }
            Directory.CreateDirectory(Folder);
            string output = Path.Combine(Folder, name + ".mp4");
            if (File.Exists(output) && new FileInfo(output).Length > 0)
            {
                File.SetLastWriteTimeUtc(output, DateTime.UtcNow);
                return output;
            }

            PruneCache();
            cancellation.ThrowIfCancellationRequested();
            var source = await StorageFile.GetFileFromPathAsync(path).AsTask(cancellation).ConfigureAwait(false);
            var properties = await source.Properties.GetVideoPropertiesAsync().AsTask(cancellation).ConfigureAwait(false);
            if (properties.Width == 0 || properties.Height == 0) return path;
            var size = PreviewSize(properties.Width, properties.Height);
            var video = VideoEncodingProperties.CreateH264();
            video.Width = size.Width;
            video.Height = size.Height;
            video.FrameRate.Numerator = 12;
            video.FrameRate.Denominator = 1;
            video.Bitrate = 400000;
            video.PixelAspectRatio.Numerator = 1;
            video.PixelAspectRatio.Denominator = 1;
            var profile = new MediaEncodingProfile {
                Container = new ContainerEncodingProperties { Subtype = MediaEncodingSubtypes.Mpeg4 },
                Video = video
            };
            pending = Path.Combine(Folder, name + ".partial.mp4");
            var folder = await StorageFolder.GetFolderFromPathAsync(Folder).AsTask(cancellation).ConfigureAwait(false);
            var destination = await folder.CreateFileAsync(Path.GetFileName(pending), CreationCollisionOption.ReplaceExisting)
                .AsTask(cancellation).ConfigureAwait(false);
            var encoder = new MediaTranscoder { HardwareAccelerationEnabled = true, AlwaysReencode = true };
            var operation = await encoder.PrepareFileTranscodeAsync(source, destination, profile)
                .AsTask(cancellation).ConfigureAwait(false);
            if (!operation.CanTranscode) return path;
            await operation.TranscodeAsync().AsTask(cancellation).ConfigureAwait(false);
            if (new FileInfo(pending).Length == 0) return path;
            if (File.Exists(output)) File.Delete(output);
            File.Move(pending, output);
            return output;
        }
        catch (Exception) when (!cancellation.IsCancellationRequested)
        {
            return path;
        }
        finally
        {
            if (pending != null)
            {
                try { File.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            EncodeSlot.Release();
        }
    }

    internal static (uint Width, uint Height) PreviewSize(uint width, uint height)
    {
        double scale = Math.Min(1.0, Math.Min(640.0 / width, 360.0 / height));
        return ((uint)Math.Max(2, Math.Floor(width * scale / 2) * 2),
                (uint)Math.Max(2, Math.Floor(height * scale / 2) * 2));
    }

    private static void PruneCache()
    {
        var files = new DirectoryInfo(Folder).GetFiles("*.mp4")
            .Where(file => !file.Name.EndsWith(".partial.mp4", StringComparison.OrdinalIgnoreCase)).ToArray();
        long total = files.Sum(file => file.Length);
        foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
        {
            if (total < CacheBudget) break;
            try
            {
                long size = file.Length;
                file.Delete();
                total -= size;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
