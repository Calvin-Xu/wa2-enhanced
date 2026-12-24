// SPDX-License-Identifier: MIT
// Export-only derivatives. Original game/word audio and retained frames are
// never rewritten. No Godot, Anki, profile, dictionary, or scene dependencies.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

internal static class EnhancedAnkiMedia
{
    private const int MaxAudio = 24 << 20, MaxImage = 8 << 20;
    internal const int ScreenshotWidth = 1280, ScreenshotHeight = 720;
    private static readonly SemaphoreSlim EncoderGate = new(1, 1);
    internal sealed record Screenshot(byte[] Data, string Extension);
    private static readonly object WorkerGate = new();
    private static readonly CancellationTokenSource Lifetime = new();
    private static System.Threading.Thread preparation;
    private static MediaWorker worker;
    private static bool started;
    private static string preparationError;
    private static Task shutdown;
    internal static Action<string> Diagnostic;

    internal static void Warmup(string workspace, string uv)
    {
        lock (WorkerGate)
        {
            if (started || Lifetime.IsCancellationRequested) return;
            started = true;
            preparation = new System.Threading.Thread(() => {
                MediaWorker created = null;
                try
                {
                    Diagnostic?.Invoke("anki.media.worker.start.begin");
                    created = MediaWorker.Start(workspace, uv, FindFfmpeg(), Lifetime.Token);
                    lock (WorkerGate) { Lifetime.Token.ThrowIfCancellationRequested(); worker = created; created = null; }
                    Diagnostic?.Invoke("anki.media.worker.start.end");
                }
                catch (Exception error) { lock (WorkerGate) preparationError = error.Message; }
                finally { created?.Stop(); }
            }) { IsBackground = true, Name = "WA2 Anki media preparation", Priority = ThreadPriority.BelowNormal };
            try { preparation.Start(); } catch (Exception error) { preparationError = error.Message; preparation = null; }
        }
    }

    internal static Task Shutdown()
    {
        TaskCompletionSource<bool> completion;
        lock (WorkerGate)
        {
            if (shutdown != null) return shutdown;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            shutdown = completion.Task;
            _ = shutdown.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
        Lifetime.Cancel();
        _ = Task.Run(() => {
            try
            {
                System.Threading.Thread pending;
                lock (WorkerGate) pending = preparation;
                // Startup owns an unpublished child until its finally retires
                // it. Completion must include that thread, including cancel.
                if (pending != null && !pending.Join(TimeSpan.FromSeconds(6)))
                    throw new TimeoutException("Anki media startup did not finish cancellation");
                MediaWorker owned;
                lock (WorkerGate) { owned = worker; worker = null; }
                owned?.Stop();
                completion.TrySetResult(true);
            }
            catch (Exception error)
            { lock (WorkerGate) preparationError = error.Message; completion.TrySetException(error); }
        });
        return completion.Task;
    }

    internal static Task<byte[]> EncodeAacAsync(byte[] source, string format, CancellationToken cancellation = default)
    {
        if (source == null || source.Length == 0 || source.Length > MaxAudio || format is not ("wav" or "ogg" or "mp3"))
            throw new InvalidDataException("Anki audio conversion requires bounded WAV, Ogg or MP3 media.");
        // Dispatch keeps pipe and temporary-file I/O off the Godot thread when
        // an injected/local HTTP check completes inline. Startup happens once.
        return Task.Run(async () =>
        {
            byte[] encoded = await ConvertAsync(source, format, "aac", MaxAudio, cancellation).ConfigureAwait(false);
            if (encoded.Length < 16 || !encoded.AsSpan(4, 4).SequenceEqual("ftyp"u8))
                throw new InvalidDataException("Anki AAC conversion returned no M4A container.");
            return encoded;
        }, cancellation);
    }

    internal static Task<byte[]> CapScreenshotAsync(byte[] source, CancellationToken cancellation = default)
    {
        (int width, int height) = PngSize(source);
        cancellation.ThrowIfCancellationRequested();
        // No recompression or enlargement for the ordinary retained 1280x720
        // frame, or for a smaller source supplied by another caller.
        if (width <= ScreenshotWidth && height <= ScreenshotHeight) return Task.FromResult(source);
        return Task.Run(async () =>
        {
            byte[] encoded = await ConvertAsync(source, "image2pipe", "png", MaxImage, cancellation).ConfigureAwait(false);
            (int resultWidth, int resultHeight) = PngSize(encoded);
            if (resultWidth > ScreenshotWidth || resultHeight > ScreenshotHeight || resultWidth > width || resultHeight > height)
                throw new InvalidDataException("Anki screenshot conversion exceeded its dimensions.");
            return encoded;
        }, cancellation);
    }

    internal static async Task<Screenshot> EncodeScreenshotAsync(byte[] source, CancellationToken cancellation = default)
    {
        byte[] png = await CapScreenshotAsync(source, cancellation).ConfigureAwait(false);
        return await Task.Run(async () =>
        {
            byte[] jpeg = await ConvertAsync(png, "image2pipe", "jpeg", MaxImage, cancellation).ConfigureAwait(false);
            if (JpegSize(jpeg) != PngSize(png))
                throw new InvalidDataException("Anki JPEG conversion changed screenshot dimensions.");
            // Full chroma resolution preserves colored text edges. Tiny/flat
            // frames can still compress better losslessly, so retain that PNG.
            return jpeg.Length < png.Length ? new Screenshot(jpeg, "jpg") : new Screenshot(png, "png");
        }, cancellation).ConfigureAwait(false);
    }

    private static (int Width, int Height) JpegSize(byte[] jpeg)
    {
        if (jpeg == null || jpeg.Length < 4 || jpeg.Length > MaxImage ||
            jpeg[0] != 0xff || jpeg[1] != 0xd8 || jpeg[^2] != 0xff || jpeg[^1] != 0xd9)
            throw new InvalidDataException("Anki screenshot conversion returned no bounded JPEG.");
        int position = 2;
        while (position < jpeg.Length - 2)
        {
            if (jpeg[position++] != 0xff) break;
            while (position < jpeg.Length && jpeg[position] == 0xff) position++;
            if (position >= jpeg.Length) break;
            byte marker = jpeg[position++];
            if (marker is 0xda or 0xd9 || position > jpeg.Length - 2) break;
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position, 2));
            if (length < 2 || length > jpeg.Length - position) break;
            if (marker is >= 0xc0 and <= 0xcf && marker is not (0xc4 or 0xc8 or 0xcc) && length >= 8)
                return (BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position + 5, 2)),
                    BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(position + 3, 2)));
            position += length;
        }
        throw new InvalidDataException("Anki JPEG conversion returned no image dimensions.");
    }

    private static (int Width, int Height) PngSize(byte[] png)
    {
        if (png == null || png.Length < 33 || png.Length > MaxImage ||
            !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(8, 4)) != 13 || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Anki screenshot is not a bounded PNG.");
        int width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        int height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        if (width <= 0 || height <= 0 || (long)width * height > 32 * 1024 * 1024)
            throw new InvalidDataException("Anki screenshot dimensions exceed the decoding limit.");
        return (width, height);
    }

    private static async Task<byte[]> ConvertAsync(byte[] source, string format, string kind, int limit,
        CancellationToken cancellation)
    {
        await EncoderGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            MediaWorker ready;
            lock (WorkerGate) ready = worker;
            if (ready == null) throw new IOException(preparationError ?? "Anki media encoder is still preparing.");
            Diagnostic?.Invoke("anki.media.convert." + kind + ".begin");
            try { return await ready.Convert(source, kind, format, limit, cancellation).ConfigureAwait(false); }
            finally { Diagnostic?.Invoke("anki.media.convert." + kind + ".end"); }
        }
        finally { EncoderGate.Release(); }
    }

    private sealed class MediaWorker
    {
        private sealed class MediaRejectedException : IOException
        { internal MediaRejectedException() : base("Anki media conversion failed") { } }
        private readonly Process child;
        private readonly CancellationTokenSource pipes = new();
        private readonly object stopGate = new();
        private readonly Task errors;
        private int stopped;
        private long nextId;
        private MediaWorker(Process child) { this.child = child; errors = DrainErrors(child.StandardError.BaseStream, pipes.Token); }

        internal static MediaWorker Start(string workspace, string uv, string ffmpeg, CancellationToken cancellation)
        {
            if (!Path.IsPathFullyQualified(workspace)) throw new IOException("Anki media workspace is unavailable");
            cancellation.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(uv) { UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = workspace, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in new[] { "run", "--offline", "--python", "3.13.5", "--script",
                Path.Combine(workspace, "tools", "enhanced_lookup_worker.py"), "--media-server", "--ffmpeg", ffmpeg }) start.ArgumentList.Add(argument);
            start.Environment["UV_NO_PROGRESS"] = "1";
            var session = new MediaWorker(Process.Start(start) ?? throw new IOException("Anki media helper did not start"));
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                using var frame = JsonDocument.Parse(ReadLine(session.child.StandardOutput.BaseStream, timeout.Token).GetAwaiter().GetResult());
                if (frame.RootElement.GetProperty("op").GetString() != "ready" ||
                    frame.RootElement.GetProperty("schema").GetString() != "wa2.enhanced-anki-media.v1")
                    throw new IOException("Anki media helper protocol mismatch");
                return session;
            }
            catch { session.Stop(); throw; }
        }

        internal async Task<byte[]> Convert(byte[] source, string kind, string format, int maximum, CancellationToken cancellation)
        {
            if (Volatile.Read(ref stopped) != 0) throw new IOException("Anki media encoder stopped; restart the application.");
            // A popup may close during conversion. Drain that bounded response
            // before honoring its cancellation so the healthy session survives.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(50));
            try
            {
                cancellation.ThrowIfCancellationRequested();
                long id = Interlocked.Increment(ref nextId);
                byte[] header = JsonSerializer.SerializeToUtf8Bytes(new { op = "convert", id, kind, format, length = source.Length });
                Stream input = child.StandardInput.BaseStream, output = child.StandardOutput.BaseStream;
                await input.WriteAsync(header, timeout.Token).ConfigureAwait(false);
                await input.WriteAsync(new byte[] { 10 }, timeout.Token).ConfigureAwait(false);
                for (int offset = 0; offset < source.Length; offset += 65536)
                    await input.WriteAsync(source.AsMemory(offset, Math.Min(65536, source.Length - offset)), timeout.Token).ConfigureAwait(false);
                await input.FlushAsync(timeout.Token).ConfigureAwait(false);
                using var frame = JsonDocument.Parse(await ReadLine(output, timeout.Token).ConfigureAwait(false));
                var reply = frame.RootElement;
                if (reply.GetProperty("op").GetString() != "result" || reply.GetProperty("id").GetInt64() != id)
                    throw new IOException("Anki media response identity mismatch");
                int length = reply.GetProperty("length").GetInt32();
                if (!reply.GetProperty("ok").GetBoolean())
                {
                    // A complete matching rejection has no pending payload.
                    // Invalid source audio must not retire a healthy encoder.
                    if (length != 0 || reply.GetProperty("error").GetString() != "media_conversion_failed")
                        throw new IOException("Invalid Anki media rejection frame");
                    throw new MediaRejectedException();
                }
                if (length <= 0 || length >= maximum) throw new IOException("Anki media output exceeds its size limit");
                byte[] encoded = new byte[length];
                await output.ReadExactlyAsync(encoded, timeout.Token).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                return encoded;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !timeout.IsCancellationRequested)
            { throw; }
            catch (MediaRejectedException)
            { cancellation.ThrowIfCancellationRequested(); throw; }
            catch
            {
                Stop(); // Never reuse a stream with an incomplete response.
                cancellation.ThrowIfCancellationRequested();
                if (timeout.IsCancellationRequested) throw new TimeoutException("Anki media conversion timed out");
                throw;
            }
        }

        private static async Task<string> ReadLine(Stream input, CancellationToken cancellation)
        {
            byte[] frame = new byte[4096], one = new byte[1];
            int length = 0;
            while (length < frame.Length)
            {
                await input.ReadExactlyAsync(one, cancellation).ConfigureAwait(false);
                if (one[0] == 10) return Encoding.UTF8.GetString(frame, 0, length);
                frame[length++] = one[0];
            }
            throw new IOException("Anki media response header exceeds its bound");
        }

        private static async Task DrainErrors(Stream input, CancellationToken cancellation)
        {
            byte[] chunk = new byte[4096];
            try { while (await input.ReadAsync(chunk, cancellation).ConfigureAwait(false) != 0) { } }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
        }

        internal void Stop()
        {
            lock (stopGate)
            {
                if (Interlocked.Exchange(ref stopped, 1) != 0) return;
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); child.WaitForExit(2000); }
                catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
                finally
                {
                    pipes.Cancel();
                    Close(child.StandardInput); Close(child.StandardOutput); Close(child.StandardError);
                    try { errors.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
                    catch { _ = errors.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
                    child.Dispose(); pipes.Dispose();
                }
            }
        }

        private static void Close(IDisposable stream)
        {
            try { stream.Dispose(); }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }
    }
    private static string FindFfmpeg()
    {
        // Finder-launched macOS apps need the Homebrew locations because their
        // environment commonly omits the interactive shell's PATH additions.
        var candidates = new List<string> { "/opt/homebrew/bin/ffmpeg", "/usr/local/bin/ffmpeg" };
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(directory => Path.Combine(directory, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg")));
        return candidates.FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("FFmpeg is required to export Anki AAC audio and compressed screenshots.");
    }
}
