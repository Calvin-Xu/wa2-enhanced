// SPDX-License-Identifier: MIT
// Worker-only encoding. Full-chroma AVIF uses one helper codec thread;
// Apple's ImageIO supplies HEIC. No scene or GPU calls occur here.
using Godot;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Json;
using System.Buffers.Binary;

public static class EnhancedScreenshotCodec
{
    public static readonly string[] Formats = { "avif", "heic", "webp", "webp-lossless", "png" };
    public static bool IsFormat(string value) => Array.IndexOf(Formats, value) >= 0;
    public static bool IsLossy(string value) => value is "avif" or "heic" or "webp";
    public static string Extension(string value) => value == "webp-lossless" ? "webp" : value;

    private static readonly object PreparationGate = new();
    private static readonly CancellationTokenSource Lifetime = new();
    private static HelperSession helper;
    private static System.Threading.Thread preparation;
    private static bool preparationStarted;
    private static string preparationError;
    public static bool IsReady { get { lock (PreparationGate) return helper?.IsReady == true && !Lifetime.IsCancellationRequested; } }
    public static string PreparationError { get { lock (PreparationGate) return preparationError; } }

    // Process.Start on macOS can briefly suspend other managed threads even on
    // a background worker. Start exactly once before gameplay; S only uses the
    // existing pipe session. A failed session requires an application restart.
    public static void Warmup(string workspace, string uv)
    {
        lock (PreparationGate)
        {
            if (preparationStarted || Lifetime.IsCancellationRequested) return;
            preparationStarted = true;
            preparation = new System.Threading.Thread(() =>
            {
                HelperSession created = null;
                try
                {
                    if (OperatingSystem.IsMacOS()) pthread_set_qos_class_self_np(0x11, 0);
                    created = HelperSession.Start(workspace, uv, Lifetime.Token);
                    lock (PreparationGate)
                    {
                        Lifetime.Token.ThrowIfCancellationRequested();
                        if (!created.IsReady) throw new IOException("Screenshot encoder exited during preparation");
                        helper = created; created = null;
                    }
                }
                catch (Exception error)
                {
                    lock (PreparationGate) preparationError = error.Message;
                }
                finally { created?.Stop(); }
            }) { IsBackground = true, Name = "WA2 screenshot preparation", Priority = ThreadPriority.BelowNormal };
            try { preparation.Start(); }
            catch (Exception error) { preparationError = error.Message; preparation = null; }
        }
    }

    // Teardown only, after the screenshot writer has been cancelled and joined.
    public static void Shutdown()
    {
        Lifetime.Cancel();
        System.Threading.Thread pending;
        lock (PreparationGate) pending = preparation;
        pending?.Join();
        HelperSession owned;
        lock (PreparationGate) { owned = helper; helper = null; }
        owned?.Stop();
    }

    private static void SessionFailed(HelperSession session, string message)
    {
        lock (PreparationGate)
            if (helper == session) preparationError = message;
    }

    public static void Encode(EnhancedScreenshotPixels pixels, Vector2I size, string format, int quality, string workspace, string uv, Stream destination, CancellationToken cancellation)
    {
        if (!IsFormat(format) || quality is < 70 or > 100 || pixels.Length != checked(size.X * size.Y * 4))
            throw new ArgumentException("Invalid screenshot encoding request");
        if (OperatingSystem.IsMacOS()) pthread_set_qos_class_self_np(0x11, 0); // Utility, below interactive/audio work.
        cancellation.ThrowIfCancellationRequested();
        if (format == "heic") AppleEncode(pixels, size, format, quality, destination);
        else
        {
            HelperSession ready;
            lock (PreparationGate) ready = helper;
            if (ready?.IsReady != true || ready.Workspace != workspace || ready.Executable != uv)
                throw new IOException(PreparationError ?? "Screenshot encoder is still preparing");
            ready.Encode(pixels, size, format, quality, destination, cancellation).GetAwaiter().GetResult();
        }
    }

    private sealed class HelperSession
    {
        private readonly Process child;
        private readonly object stateGate = new(), stopGate = new();
        private readonly CancellationTokenSource pipeLifetime = new();
        private readonly Task<byte[]> errors;
        private bool exited, stopping, disposed;
        private int ready, busy;
        public string Workspace { get; }
        public string Executable { get; }
        public bool IsReady => Volatile.Read(ref ready) != 0;

        private HelperSession(Process child, string workspace, string executable)
        {
            this.child = child; Workspace = workspace; Executable = executable;
            child.Exited += Exited;
            child.EnableRaisingEvents = true;
            errors = ReadErrors(child.StandardError.BaseStream, pipeLifetime.Token);
        }

        private void Exited(object sender, EventArgs args)
        {
            bool unexpected;
            lock (stateGate) { exited = true; Volatile.Write(ref ready, 0); unexpected = !stopping; }
            if (unexpected) SessionFailed(this, "Screenshot encoder stopped; restart the application to prepare it again");
        }

        public static HelperSession Start(string workspace, string uv, CancellationToken cancellation)
        {
            if (!Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(uv))
                throw new IOException("Screenshot helper configuration is unavailable");
            cancellation.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(uv) { UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = workspace, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string argument in new[] { "run", "--offline", "--python", "3.12.8",
                Path.Combine(workspace, "tools", "enhanced_screenshot_encode.py"), "--serve" })
                start.ArgumentList.Add(argument);
            start.Environment["UV_NO_PROGRESS"] = "1";
            var process = Process.Start(start) ?? throw new IOException("Screenshot encoder helper did not start");
            HelperSession session = null;
            try
            {
                session = new HelperSession(process, workspace, uv);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                byte[] handshake = new byte[6];
                process.StandardOutput.BaseStream.ReadExactlyAsync(handshake, timeout.Token).AsTask().GetAwaiter().GetResult();
                if (Encoding.ASCII.GetString(handshake) != "READY\n") throw new IOException("Invalid screenshot encoder handshake");
                bool processExited = process.HasExited;
                lock (session.stateGate)
                {
                    if (session.exited || processExited) throw new IOException("Screenshot encoder exited during preparation");
                    Volatile.Write(ref session.ready, 1);
                }
                return session;
            }
            catch (Exception failure)
            {
                if (session != null)
                {
                    session.Stop();
                    throw new IOException("Screenshot encoder preparation failed" + session.ErrorDetail(), failure);
                }
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); process.WaitForExit(5000); }
                finally { process.Dispose(); }
                throw;
            }
        }

        public async Task Encode(EnhancedScreenshotPixels pixels, Vector2I size, string format, int quality,
            Stream destination, CancellationToken cancellation)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new IOException("Screenshot encoder is busy");
            Exception outputFailure = null;
            try
            {
                if (!IsReady) throw new IOException("Screenshot encoder is unavailable");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(90));
                byte[] header = JsonSerializer.SerializeToUtf8Bytes(new { width = size.X, height = size.Y, format, quality });
                if (header.Length >= 1024) throw new IOException("Screenshot request header is too large");
                Stream input = child.StandardInput.BaseStream, output = child.StandardOutput.BaseStream;
                await input.WriteAsync(header, timeout.Token).ConfigureAwait(false);
                await input.WriteAsync(new byte[] { 10 }, timeout.Token).ConfigureAwait(false);
                byte[] chunk = new byte[65536];
                for (int offset = 0; offset < pixels.Length; offset += chunk.Length)
                {
                    int count = Math.Min(chunk.Length, pixels.Length - offset);
                    Marshal.Copy(pixels.Pointer + offset, chunk, 0, count);
                    await input.WriteAsync(chunk.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                }
                await input.FlushAsync(timeout.Token).ConfigureAwait(false);
                byte[] reply = new byte[8];
                await output.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
                ulong length = BinaryPrimitives.ReadUInt64BigEndian(reply);
                if (length is 0 or > 64 * 1024 * 1024) throw new IOException("Screenshot reply length is invalid");
                for (ulong remaining = length; remaining != 0;)
                {
                    int count = (int)Math.Min((ulong)chunk.Length, remaining);
                    await output.ReadExactlyAsync(chunk.AsMemory(0, count), timeout.Token).ConfigureAwait(false);
                    if (outputFailure == null)
                    {
                        try { await destination.WriteAsync(chunk.AsMemory(0, count), timeout.Token).ConfigureAwait(false); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException)
                        {
                            // A full disk or closed output does not invalidate
                            // the codec stream. Drain this reply, then report
                            // the write failure and keep the helper ready.
                            outputFailure = error;
                        }
                    }
                    remaining -= (ulong)count;
                }
            }
            catch (Exception failure)
            {
                Volatile.Write(ref ready, 0);
                Stop();
                string message = "Screenshot encoding failed" + ErrorDetail() + "; restart the application to prepare the encoder again";
                SessionFailed(this, message);
                throw new IOException(message, failure);
            }
            finally { Volatile.Write(ref busy, 0); }
            if (outputFailure != null)
                throw new IOException("Screenshot file write failed: " + outputFailure.Message, outputFailure);
        }

        private static async Task<byte[]> ReadErrors(Stream input, CancellationToken cancellation)
        {
            using var captured = new MemoryStream(16384);
            byte[] chunk = new byte[4096];
            try
            {
                int count;
                while ((count = await input.ReadAsync(chunk, cancellation).ConfigureAwait(false)) != 0)
                {
                    int keep = Math.Min(count, 16384 - (int)captured.Length);
                    if (keep != 0) captured.Write(chunk, 0, keep);
                    // Continue draining after the cap so stderr cannot block the child.
                }
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
            return captured.ToArray();
        }

        private string ErrorDetail()
        {
            string detail = errors.IsCompletedSuccessfully ? Encoding.UTF8.GetString(errors.Result).Trim() : "";
            if (detail.Length > 1024) detail = detail[..1024];
            return detail.Length == 0 ? "" : ": " + detail;
        }

        public void Stop()
        {
            lock (stopGate)
            {
                if (disposed) return;
                lock (stateGate) { stopping = true; Volatile.Write(ref ready, 0); }
                try
                {
                    if (!child.HasExited) child.Kill(entireProcessTree: true);
                    if (!child.WaitForExit(5000)) SessionFailed(this, "Screenshot encoder did not stop within its shutdown deadline");
                }
                catch (Exception error)
                {
                    SessionFailed(this, "Screenshot encoder shutdown failed: " + error.Message);
                    // If descendant enumeration failed, still retire the exact
                    // process we started. Never signal unrelated global actors.
                    try { if (!child.HasExited) child.Kill(); child.WaitForExit(2000); } catch { }
                }
                finally
                {
                    pipeLifetime.Cancel();
                    child.Exited -= Exited;
                    try { child.StandardInput.Close(); } catch (IOException) { }
                    try { child.StandardOutput.Close(); } catch (IOException) { }
                    try { child.StandardError.Close(); } catch (IOException) { }
                    try { errors.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
                    catch (Exception error)
                    {
                        SessionFailed(this, "Screenshot stderr shutdown failed: " + error.Message);
                        // Closing/cancelling the pipe normally completes this
                        // immediately. Still observe a delayed task's exception
                        // without making application teardown wait indefinitely.
                        _ = errors.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    }
                    child.Dispose(); pipeLifetime.Dispose(); disposed = true;
                }
            }
        }
    }

    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string IO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
    private static nint Symbol(nint library, string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(library, name));
    private static nint Need(nint value) => value != 0 ? value : throw new IOException("Screenshot encoder allocation failed");
    private static void AppleEncode(EnhancedScreenshotPixels pixels, Vector2I size, string format, int quality, Stream output)
    {
        if (!OperatingSystem.IsMacOS()) throw new NotSupportedException("Apple screenshot encoding requires macOS");
        nint cf = 0, cg = 0, io = 0, data = 0, type = 0, number = 0, properties = 0;
        nint provider = 0, color = 0, image = 0, destination = 0;
        nint pool = objc_autoreleasePoolPush();
        try
        {
            cf = NativeLibrary.Load(CF); cg = NativeLibrary.Load(CG); io = NativeLibrary.Load(IO);
            provider = Need(CGDataProviderCreateWithData(0, pixels.Pointer, (nuint)pixels.Length, 0));
            color = Need(CGColorSpaceCreateWithName(Symbol(cg, "kCGColorSpaceSRGB")));
            // RGBA8 in memory; screenshots have an opaque background. Skip the
            // alpha byte without premultiplying RGB or changing the dimensions.
            image = Need(CGImageCreate((nuint)size.X, (nuint)size.Y, 8, 32, (nuint)(size.X * 4), color,
                0x4005, provider, 0, false, 0));
            data = Need(CFDataCreateMutable(0, 0));
            type = Need(CFStringCreateWithCString(0, "public." + format, 0x08000100));
            double q = quality / 100.0;
            number = Need(CFNumberCreate(0, 13, ref q)); // kCFNumberDoubleType
            properties = Need(CFDictionaryCreate(0, new[] { Symbol(io, "kCGImageDestinationLossyCompressionQuality") },
                new[] { number }, 1, NativeLibrary.GetExport(cf, "kCFTypeDictionaryKeyCallBacks"),
                NativeLibrary.GetExport(cf, "kCFTypeDictionaryValueCallBacks")));
            destination = CGImageDestinationCreateWithData(data, type, 1, 0);
            if (destination == 0) throw new NotSupportedException("This macOS version cannot encode " + format.ToUpperInvariant());
            CGImageDestinationAddImage(destination, image, properties);
            if (!CGImageDestinationFinalize(destination)) throw new IOException(format.ToUpperInvariant() + " screenshot encoding failed");
            long length = CFDataGetLength(data);
            if (length is <= 0 or > 64 * 1024 * 1024) throw new IOException("Screenshot encoded size is invalid");
            byte[] chunk = new byte[65536]; nint bytes = CFDataGetBytePtr(data);
            for (int offset = 0; offset < length; offset += chunk.Length)
            {
                int count = (int)Math.Min(chunk.Length, length - offset);
                Marshal.Copy(bytes + offset, chunk, 0, count);
                output.Write(chunk, 0, count);
            }
        }
        finally
        {
            // Image/provider release their borrowed pixels before the caller
            // disposes the independently owned unmanaged allocation.
            foreach (nint value in new[] { destination, image, provider, color, properties, number, type, data })
                if (value != 0) CFRelease(value);
            objc_autoreleasePoolPop(pool);
            if (io != 0) NativeLibrary.Free(io);
            if (cg != 0) NativeLibrary.Free(cg);
            if (cf != 0) NativeLibrary.Free(cf);
        }
    }

    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern int pthread_set_qos_class_self_np(uint qos, int relativePriority);
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern nint objc_autoreleasePoolPush();
    [DllImport("/usr/lib/libobjc.A.dylib")] private static extern void objc_autoreleasePoolPop(nint pool);
    [DllImport(CF)] private static extern nint CFDataCreateMutable(nint allocator, nint capacity);
    [DllImport(CF)] private static extern nint CFDataGetLength(nint data);
    [DllImport(CF)] private static extern nint CFDataGetBytePtr(nint data);
    [DllImport(CF)] private static extern nint CFStringCreateWithCString(nint allocator, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, uint encoding);
    [DllImport(CF)] private static extern nint CFNumberCreate(nint allocator, nint type, ref double value);
    [DllImport(CF)] private static extern nint CFDictionaryCreate(nint allocator, nint[] keys, nint[] values, nint count, nint keyCallbacks, nint valueCallbacks);
    [DllImport(CF)] private static extern void CFRelease(nint value);
    [DllImport(CG)] private static extern nint CGDataProviderCreateWithData(nint info, nint data, nuint size, nint release);
    [DllImport(CG)] private static extern nint CGColorSpaceCreateWithName(nint name);
    [DllImport(CG)] private static extern nint CGImageCreate(nuint width, nuint height, nuint bits, nuint pixelBits, nuint stride,
        nint color, uint bitmapInfo, nint provider, nint decode, [MarshalAs(UnmanagedType.I1)] bool interpolate, uint intent);
    [DllImport(IO)] private static extern nint CGImageDestinationCreateWithData(nint data, nint type, nuint count, nint options);
    [DllImport(IO)] private static extern void CGImageDestinationAddImage(nint destination, nint image, nint properties);
    [DllImport(IO)] [return: MarshalAs(UnmanagedType.I1)] private static extern bool CGImageDestinationFinalize(nint destination);
}
