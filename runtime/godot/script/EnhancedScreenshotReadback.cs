// SPDX-License-Identifier: MIT
// macOS Compatibility readback: submit to a PBO, poll a fence without waiting,
// and copy mapped bytes on one worker. Never fall back to Texture2D.GetImage().
using Godot;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// Ownership crosses the render/copy/encoder boundary without a full-frame
// managed array. Keeping 4K RGBA on the LOH caused generation-2 collections.
public sealed class EnhancedScreenshotPixels : IDisposable
{
    private IntPtr pointer;
    public int Length { get; }
    public IntPtr Pointer
    {
        get
        {
            IntPtr value = Volatile.Read(ref pointer);
            return value != IntPtr.Zero ? value : throw new ObjectDisposedException(nameof(EnhancedScreenshotPixels));
        }
    }

    private EnhancedScreenshotPixels(int length)
    {
        if (length <= 0 || length > 64 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(length));
        pointer = Marshal.AllocHGlobal(length);
        if (pointer == IntPtr.Zero) throw new OutOfMemoryException("Screenshot pixel allocation failed");
        Length = length;
    }
    internal static EnhancedScreenshotPixels Allocate(int length) => new(length);
    private void Release()
    {
        IntPtr owned = Interlocked.Exchange(ref pointer, IntPtr.Zero);
        if (owned != IntPtr.Zero) Marshal.FreeHGlobal(owned);
    }
    public void Dispose() { Release(); GC.SuppressFinalize(this); }
    ~EnhancedScreenshotPixels() => Release();
}

public sealed class EnhancedScreenshotReadback : IDisposable
{
    private const string OpenGL = "/System/Library/Frameworks/OpenGL.framework/OpenGL";
    private const uint Texture2D = 0x0DE1, TextureBinding2D = 0x8069, TextureWidth = 0x1000, TextureHeight = 0x1001;
    private const uint PixelPackBuffer = 0x88EB, PixelPackBufferBinding = 0x88ED, StreamRead = 0x88E1;
    private const uint Rgba = 0x1908, UnsignedByte = 0x1401, MapReadBit = 1, SyncGpuCommandsComplete = 0x9117;
    private const uint AlreadySignaled = 0x911A, TimeoutExpired = 0x911B, ConditionSatisfied = 0x911C;
    private static readonly uint[] PackNames = { 0x0D00, 0x0D01, 0x0D02, 0x0D03, 0x0D04, 0x0D05, 0x806B, 0x806C };
    private readonly Rid texture;
    private readonly Vector2I size;
    private readonly int byteCount;
    private readonly TaskCompletionSource<EnhancedScreenshotPixels> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<EnhancedScreenshotPixels> copy;
    private uint buffer;
    private IntPtr fence, mapped, shareGroup;
    private bool submitted;
    private int queued, cancelled;
    private Exception failure;

    public Task<EnhancedScreenshotPixels> Pixels => result.Task;
    public double SubmitMilliseconds { get; private set; }
    public double MaximumPollMilliseconds { get; private set; }
    public double MapMilliseconds { get; private set; }
    public double CopyMilliseconds { get; private set; }
    public int FencePolls { get; private set; }
    public int CopyThread { get; private set; }
    public int RenderThread { get; private set; }

    private EnhancedScreenshotReadback(Rid texture, Vector2I size)
    {
        if (!OperatingSystem.IsMacOS() || RenderingServer.GetCurrentRenderingMethod() != "gl_compatibility" ||
            RenderingServer.GetCurrentRenderingDriverName() != "opengl3")
            throw new NotSupportedException("Asynchronous screenshots require the macOS OpenGL renderer");
        long bytes = (long)size.X * size.Y * 4;
        if (!texture.IsValid || size.X <= 0 || size.Y <= 0 || size.X > 8192 || size.Y > 8192 || bytes > 64 * 1024 * 1024)
            throw new ArgumentOutOfRangeException(nameof(size), "Screenshot readback exceeds its bounded RGBA buffer");
        this.texture = texture; this.size = size; byteCount = checked((int)bytes);
    }

    // Keep the one-shot viewport alive and unchanged until Pixels completes.
    // Prefer RenderingServer.ViewportGetTexture(viewport.GetViewportRid()) so
    // the RID identifies its real render target rather than a texture proxy.
    public static EnhancedScreenshotReadback Begin(Rid texture, Vector2I size)
    {
        var value = new EnhancedScreenshotReadback(texture, size);
        value.Poll();
        return value;
    }

    // Call once per frame. A pending render callback prevents queue growth.
    public void Poll()
    {
        if (Pixels.IsCompleted || Interlocked.CompareExchange(ref queued, 1, 0) != 0) return;
        try { RenderingServer.CallOnRenderThread(Callable.From(Step)); }
        catch (Exception error) { SchedulingFailed(error); }
    }

    private void SchedulingFailed(Exception error)
    {
        failure ??= error;
        Volatile.Write(ref queued, 0);
        // A faulted public task lets its owner retire the render target. Keep it
        // pending while any GPU/mapped-copy resources still need render-thread
        // cleanup. A later Poll or teardown drain can safely finish that work.
        if (buffer == 0 && fence == IntPtr.Zero && mapped == IntPtr.Zero && copy == null)
            result.TrySetException(failure);
    }

    public void Cancel() { Volatile.Write(ref cancelled, 1); Poll(); }
    public void Dispose() => Cancel();

    private void Step()
    {
        long began = Stopwatch.GetTimestamp();
        try
        {
            if (Pixels.IsCompleted) return;
            if (Volatile.Read(ref cancelled) != 0 || failure != null)
            {
                // An owned mapped pointer must outlive the CPU copy, including
                // cancellation. Its worker queues another cleanup attempt.
                if (copy != null && !copy.IsCompleted) return;
                Finish(null);
                return;
            }
            EnsureContext();
            if (!submitted)
            {
                Submit();
                submitted = true;
                SubmitMilliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                return; // Never immediately map a newly submitted transfer.
            }
            if (copy != null)
            {
                if (copy.IsCompleted) Finish(copy.GetAwaiter().GetResult());
                return;
            }
            FencePolls++;
            uint state = glClientWaitSync(fence, 0, 0); // Zero timeout; no glFinish or wait loop.
            if (state == TimeoutExpired) return;
            if (state != AlreadySignaled && state != ConditionSatisfied)
                throw new IOException("Screenshot GPU fence failed (0x" + state.ToString("x") + ")");
            long mapBegan = Stopwatch.GetTimestamp();
            glGetIntegerv(PixelPackBufferBinding, out int previous);
            try
            {
                glBindBuffer(PixelPackBuffer, buffer);
                mapped = glMapBufferRange(PixelPackBuffer, IntPtr.Zero, (IntPtr)byteCount, MapReadBit);
                CheckError("map");
                if (mapped == IntPtr.Zero) throw new IOException("Screenshot GPU buffer mapping failed");
            }
            finally { glBindBuffer(PixelPackBuffer, unchecked((uint)previous)); }
            MapMilliseconds = Stopwatch.GetElapsedTime(mapBegan).TotalMilliseconds;
            StartCopy();
        }
        catch (Exception error)
        {
            failure ??= error;
            if (copy == null || copy.IsCompleted)
            {
                try { Finish(null); }
                catch (Exception cleanupError) { result.TrySetException(new AggregateException(failure, cleanupError)); }
            }
        }
        finally
        {
            MaximumPollMilliseconds = Math.Max(MaximumPollMilliseconds, Stopwatch.GetElapsedTime(began).TotalMilliseconds);
            Volatile.Write(ref queued, 0);
            // Close the race where cancellation/copy completion arrived during
            // this callback, after the worker's Poll saw it already queued.
            if (!Pixels.IsCompleted && (failure != null || Volatile.Read(ref cancelled) != 0) &&
                (copy == null || copy.IsCompleted)) Poll();
        }
    }

    private void EnsureContext()
    {
        IntPtr current = CGLGetCurrentContext();
        IntPtr group = current == IntPtr.Zero ? IntPtr.Zero : CGLGetShareGroup(current);
        // Godot's macOS windows have distinct contexts in one share group.
        // Buffers, textures and sync objects remain usable when the last drawn
        // window changes, without changing Godot's current context ourselves.
        if (group == IntPtr.Zero || shareGroup != IntPtr.Zero && group != shareGroup)
            throw new IOException("Screenshot OpenGL share group is unavailable or changed");
        shareGroup = group;
        RenderThread = System.Environment.CurrentManagedThreadId;
    }

    private void Submit()
    {
        // Godot 4.5.1 ViewportTexture::get_image delegates directly to
        // GLES3 texture_2d_get, whose desktop path uses glGetTexImage without
        // flipping rows. The same RGBA row order is retained here.
        ulong native = RenderingServer.TextureGetNativeHandle(texture);
        if (native == 0 || native > uint.MaxValue || glIsTexture((uint)native) == 0)
            throw new IOException("Screenshot render texture is unavailable");
        CheckError("before submission");
        glGetIntegerv(TextureBinding2D, out int previousTexture);
        glGetIntegerv(PixelPackBufferBinding, out int previousBuffer);
        int[] pack = new int[PackNames.Length];
        for (int i = 0; i < pack.Length; i++) glGetIntegerv(PackNames[i], out pack[i]);
        try
        {
            // Preserve the current texture unit and its binding; do not assume
            // Godot leaves unit zero or any particular pixel-store defaults.
            glBindTexture(Texture2D, (uint)native);
            glGetTexLevelParameteriv(Texture2D, 0, TextureWidth, out int width);
            glGetTexLevelParameteriv(Texture2D, 0, TextureHeight, out int height);
            if (width != size.X || height != size.Y) throw new IOException("Screenshot render extent changed");
            glGenBuffers(1, out buffer);
            glBindBuffer(PixelPackBuffer, buffer);
            glBufferData(PixelPackBuffer, (IntPtr)byteCount, IntPtr.Zero, StreamRead);
            CheckError("buffer allocation");
            for (int i = 0; i < PackNames.Length; i++) glPixelStorei(PackNames[i], i == 5 ? 1 : 0);
            glGetTexImage(Texture2D, 0, Rgba, UnsignedByte, IntPtr.Zero);
            CheckError("transfer submission");
            fence = glFenceSync(SyncGpuCommandsComplete, 0);
            if (fence == IntPtr.Zero) throw new IOException("Screenshot GPU fence creation failed");
            glFlush(); // Submit commands; unlike glFinish, this does not wait for completion.
            CheckError("fence submission");
        }
        finally
        {
            for (int i = 0; i < pack.Length; i++) glPixelStorei(PackNames[i], pack[i]);
            glBindBuffer(PixelPackBuffer, unchecked((uint)previousBuffer));
            glBindTexture(Texture2D, unchecked((uint)previousTexture));
        }
    }

    private void StartCopy()
    {
        var copied = new TaskCompletionSource<EnhancedScreenshotPixels>(TaskCreationOptions.RunContinuationsAsynchronously);
        copy = copied.Task;
        IntPtr pointer = mapped;
        var worker = new System.Threading.Thread(() =>
        {
            long began = Stopwatch.GetTimestamp();
            CopyThread = System.Environment.CurrentManagedThreadId;
            EnhancedScreenshotPixels pixels = null;
            try
            {
                pixels = EnhancedScreenshotPixels.Allocate(byteCount);
                // The fence has signaled. No GL calls or buffer mutations occur
                // on this thread; the mapping survives until this task finishes.
                memcpy(pixels.Pointer, pointer, (nuint)pixels.Length);
                CopyMilliseconds = Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                if (copied.TrySetResult(pixels)) pixels = null; // Readback now owns the allocation.
            }
            catch (Exception error) { copied.TrySetException(error); }
            finally { pixels?.Dispose(); DisposeUnpublishedCopy(); Poll(); }
        }) { IsBackground = true, Name = "WA2 screenshot pixels", Priority = ThreadPriority.BelowNormal };
        try { worker.Start(); }
        catch (Exception error) { copied.TrySetException(error); throw; }
    }

    private void DisposeUnpublishedCopy()
    {
        // A render callback can become unavailable while the CPU copy is in
        // flight. Its worker handles that race after publishing its own result.
        if ((Pixels.IsFaulted || Pixels.IsCanceled) && copy?.IsCompletedSuccessfully == true)
            copy.Result.Dispose();
    }

    private void Finish(EnhancedScreenshotPixels pixels)
    {
        EnhancedScreenshotPixels owned = pixels ?? (copy?.IsCompletedSuccessfully == true ? copy.Result : null);
        bool delivered = false;
        try
        {
            if (buffer != 0 || fence != IntPtr.Zero || mapped != IntPtr.Zero)
            {
                EnsureContext();
                glGetIntegerv(PixelPackBufferBinding, out int previous);
                try
                {
                    if (mapped != IntPtr.Zero)
                    {
                        glBindBuffer(PixelPackBuffer, buffer);
                        if (glUnmapBuffer(PixelPackBuffer) == 0) failure ??= new IOException("Screenshot GPU buffer contents became invalid");
                        mapped = IntPtr.Zero;
                    }
                    if (fence != IntPtr.Zero) { glDeleteSync(fence); fence = IntPtr.Zero; }
                    if (buffer != 0) { glDeleteBuffers(1, ref buffer); buffer = 0; }
                }
                finally { glBindBuffer(PixelPackBuffer, unchecked((uint)previous)); }
            }
            if (failure != null) result.TrySetException(failure);
            else if (Volatile.Read(ref cancelled) != 0) result.TrySetCanceled();
            else if (owned == null || owned.Length != byteCount) result.TrySetException(new IOException("Screenshot pixel copy was incomplete"));
            else delivered = result.TrySetResult(owned); // Caller owns the allocation only on success.
        }
        finally { if (!delivered) owned?.Dispose(); }
    }

    // Teardown only: wait for the bounded CPU memcpy, never for a GPU fence or
    // encoder. Normal capture/cancellation uses Poll and never calls ForceSync.
    public void DrainOnExit()
    {
        Volatile.Write(ref cancelled, 1);
        RenderingServer.CallOnRenderThread(Callable.From(() =>
        {
            if (Pixels.IsCompletedSuccessfully) return;
            try { copy?.GetAwaiter().GetResult(); }
            catch (Exception error) { failure ??= error; }
            try { Finish(null); }
            catch (Exception error) { result.TrySetException(error); }
        }));
        RenderingServer.ForceSync();
    }

    private static void CheckError(string phase)
    {
        uint error = glGetError();
        if (error != 0) throw new IOException("Screenshot OpenGL " + phase + " failed (0x" + error.ToString("x") + ")");
    }

    [DllImport(OpenGL)] private static extern IntPtr CGLGetCurrentContext();
    [DllImport(OpenGL)] private static extern IntPtr CGLGetShareGroup(IntPtr context);
    [DllImport(OpenGL)] private static extern void glGetIntegerv(uint name, out int value);
    [DllImport(OpenGL)] private static extern uint glGetError();
    [DllImport(OpenGL)] private static extern byte glIsTexture(uint texture);
    [DllImport(OpenGL)] private static extern void glBindTexture(uint target, uint texture);
    [DllImport(OpenGL)] private static extern void glGetTexLevelParameteriv(uint target, int level, uint name, out int value);
    [DllImport(OpenGL)] private static extern void glPixelStorei(uint name, int value);
    [DllImport(OpenGL)] private static extern void glGenBuffers(int count, out uint buffer);
    [DllImport(OpenGL)] private static extern void glBindBuffer(uint target, uint buffer);
    [DllImport(OpenGL)] private static extern void glBufferData(uint target, IntPtr size, IntPtr data, uint usage);
    [DllImport(OpenGL)] private static extern void glGetTexImage(uint target, int level, uint format, uint type, IntPtr pixels);
    [DllImport(OpenGL)] private static extern IntPtr glFenceSync(uint condition, uint flags);
    [DllImport(OpenGL)] private static extern uint glClientWaitSync(IntPtr sync, uint flags, ulong timeout);
    [DllImport(OpenGL)] private static extern void glDeleteSync(IntPtr sync);
    [DllImport(OpenGL)] private static extern void glFlush();
    [DllImport(OpenGL)] private static extern IntPtr glMapBufferRange(uint target, IntPtr offset, IntPtr length, uint access);
    [DllImport(OpenGL)] private static extern byte glUnmapBuffer(uint target);
    [DllImport(OpenGL)] private static extern void glDeleteBuffers(int count, ref uint buffer);
    [DllImport("/usr/lib/libSystem.B.dylib")] private static extern IntPtr memcpy(IntPtr destination, IntPtr source, nuint length);
}
