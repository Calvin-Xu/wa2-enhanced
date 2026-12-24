// SPDX-License-Identifier: MIT
// One prewarmed read-only artwork-status process; never restarted by a request.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public static class EnhancedArtworkStoreStatus
{
    private static readonly object Gate = new();
    private static readonly CancellationTokenSource Lifetime = new();
    private static TaskCompletionSource<Session> preparation;
    private static Task<(long TemporaryCount, long TemporaryBytes, long PinnedCount, long PinnedBytes)> request;
    private static Task stopping;
    private static Session current;
    private static string frozenStore, failure;
    private static bool closing;
    private static int processStarts, processId;
    public static bool IsReady { get { lock (Gate) return !closing && current?.IsReady == true; } }
    public static string PreparationError { get { lock (Gate) return failure; } }
    public static int ProcessStarts => Volatile.Read(ref processStarts);
    public static int ProcessId => Volatile.Read(ref processId);

    public static void Warmup(string workspace, string uv, string store, Func<Task> initialize)
    {
        store = Path.TrimEndingDirectorySeparator(store);
        TaskCompletionSource<Session> ready;
        lock (Gate)
        {
            if (preparation != null || closing) return;
            frozenStore = store;
            ready = preparation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        // Only startup calls this method. Process.Start may suspend other managed
        // threads even on a worker; a Settings refresh must never reach it.
        _ = Task.Run(async () =>
        {
            Session created = null;
            try
            {
                Lifetime.Token.ThrowIfCancellationRequested();
                if (!Path.IsPathFullyQualified(workspace) || !Path.IsPathFullyQualified(uv) ||
                    !Path.IsPathFullyQualified(store)) throw new IOException("Artwork status configuration is unavailable");
                await initialize().WaitAsync(TimeSpan.FromSeconds(30), Lifetime.Token).ConfigureAwait(false);
                created = await Session.StartAsync(workspace, uv, store, Lifetime.Token).ConfigureAwait(false);
                lock (Gate)
                {
                    Lifetime.Token.ThrowIfCancellationRequested();
                    if (!created.IsReady) throw new IOException("Artwork status helper exited during preparation");
                    current = created;
                    ready.TrySetResult(created);
                    created = null;
                }
            }
            catch (Exception error)
            {
                // A cancelled/unpublished session must be fully retired before
                // preparation completes, so ShutdownAsync cannot outrun cleanup.
                if (created != null) { await created.StopAsync().ConfigureAwait(false); created = null; }
                ReportFailure("Artwork status preparation failed: " + error.Message);
                ready.TrySetException(error);
            }
            finally { if (created != null) await created.StopAsync().ConfigureAwait(false); }
        });
        // Preparation may fail before a Settings window ever asks for status.
        _ = ready.Task.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    public static Task<(long TemporaryCount, long TemporaryBytes, long PinnedCount, long PinnedBytes)> QueryAsync(string store)
    {
        store = Path.TrimEndingDirectorySeparator(store);
        lock (Gate)
        {
            if (closing || preparation == null || store != frozenStore)
                return Task.FromException<(long, long, long, long)>(new IOException(
                    "Artwork status is unavailable for this folder; restart the application to prepare it"));
            // One request total, with concurrent refreshes sharing its result.
            // No growing request queue, process spawn, or disk scan on Godot's thread.
            if (request != null && !request.IsCompleted) return request;
            Task<Session> pending = preparation.Task;
            request = Task.Run(async () =>
            {
                Session session = await pending.WaitAsync(TimeSpan.FromSeconds(35), Lifetime.Token).ConfigureAwait(false);
                return await session.QueryAsync(Lifetime.Token).ConfigureAwait(false);
            });
            return request;
        }
    }

    // Await during application teardown. Calling this never joins or waits on
    // Godot's thread; cancellation, process retirement and pipe drain run off-thread.
    public static Task ShutdownAsync()
    {
        lock (Gate)
        {
            if (stopping != null) return stopping;
            closing = true;
            Task<Session> pending = preparation?.Task;
            stopping = Task.Run(async () =>
            {
                Lifetime.Cancel();
                Session owned = null;
                if (pending != null)
                    try { owned = await pending.WaitAsync(TimeSpan.FromSeconds(35)).ConfigureAwait(false); }
                    catch (Exception) { }
                if (owned != null) await owned.StopAsync().ConfigureAwait(false);
                lock (Gate) current = null;
            });
            return stopping;
        }
    }

    private static void ReportFailure(string message)
    {
        lock (Gate) failure = message;
    }

    private sealed class Session
    {
        private readonly Process child;
        private readonly string store;
        private readonly object stateGate = new(), stopGate = new();
        private readonly CancellationTokenSource pipes = new();
        private readonly Task<string> errors;
        private Task stop;
        private bool exited, retiring;
        private int ready;
        private long sequence;
        public bool IsReady => Volatile.Read(ref ready) != 0;

        private Session(Process process, string store)
        {
            child = process; this.store = store;
            child.Exited += Exited;
            child.EnableRaisingEvents = true;
            errors = DrainErrors(child.StandardError.BaseStream, pipes.Token);
        }

        private void Exited(object sender, EventArgs args)
        {
            bool unexpected;
            lock (stateGate) { exited = true; Volatile.Write(ref ready, 0); unexpected = !retiring; }
            if (unexpected) ReportFailure("Artwork status helper exited; restart the application to prepare it again");
        }

        public static async Task<Session> StartAsync(string workspace, string uv, string store, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(uv) { UseShellExecute = false, CreateNoWindow = true,
                WorkingDirectory = workspace, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (string value in new[] { "run", "--offline", "--python", "3.12.8",
                Path.Combine(workspace, "tools", "enhanced_art_store.py"), "serve-status", "--store", store })
                start.ArgumentList.Add(value);
            start.Environment["UV_NO_PROGRESS"] = "1";
            Process child = Process.Start(start) ?? throw new IOException("Artwork status helper did not start");
            Interlocked.Increment(ref processStarts); Volatile.Write(ref processId, child.Id);
            Session session = null;
            try
            {
                session = new Session(child, store);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                if (await ReadLine(child.StandardOutput.BaseStream, 16, timeout.Token).ConfigureAwait(false) != "READY")
                    throw new IOException("Invalid artwork status handshake");
                // HasExited can synchronously run Exited. Never call it under
                // stateGate (or the shared service gate).
                bool processExited = child.HasExited;
                lock (session.stateGate)
                {
                    if (session.exited || processExited) throw new IOException("Artwork status helper exited during preparation");
                    Volatile.Write(ref session.ready, 1);
                }
                return session;
            }
            catch
            {
                if (session != null) await session.StopAsync().ConfigureAwait(false);
                else
                {
                    try { if (!child.HasExited) child.Kill(entireProcessTree: true); child.WaitForExit(5000); }
                    finally { child.Dispose(); }
                }
                throw;
            }
        }

        public async Task<(long TemporaryCount, long TemporaryBytes, long PinnedCount, long PinnedBytes)> QueryAsync(CancellationToken cancellation)
        {
            try
            {
                if (!IsReady) throw new IOException("Artwork status helper is unavailable");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                long id = ++sequence;
                byte[] line = JsonSerializer.SerializeToUtf8Bytes(new { id, action = "status" });
                await child.StandardInput.BaseStream.WriteAsync(line, timeout.Token).ConfigureAwait(false);
                await child.StandardInput.BaseStream.WriteAsync(new byte[] { 10 }, timeout.Token).ConfigureAwait(false);
                await child.StandardInput.BaseStream.FlushAsync(timeout.Token).ConfigureAwait(false);
                string reply = await ReadLine(child.StandardOutput.BaseStream, 4096, timeout.Token).ConfigureAwait(false);
                using var document = JsonDocument.Parse(reply);
                var row = document.RootElement;
                if (row.GetProperty("id").GetInt64() != id ||
                    row.GetProperty("schema").GetString() != "wa2.enhanced-art-store-status.v2" ||
                    row.GetProperty("store").GetString() != store)
                    throw new IOException("Artwork status helper refused the report");
                string status = row.GetProperty("status").GetString();
                if (status == "FAIL")
                {
                    string message = row.GetProperty("error").GetString();
                    if (message == null || message.Length > 512)
                        throw new IOException("Invalid artwork status error");
                    throw new RequestRefusedException(message);
                }
                if (status != "PASS") throw new IOException("Unknown artwork status response");
                long unpinnedCount = Count(row, "unpinned_count"), unpinnedBytes = Count(row, "unpinned_bytes"),
                    pinnedCount = Count(row, "pinned_count"), pinnedBytes = Count(row, "pinned_bytes");
                return (unpinnedCount, unpinnedBytes, pinnedCount, pinnedBytes);
            }
            catch (RequestRefusedException) { throw; }
            catch (Exception error)
            {
                Volatile.Write(ref ready, 0);
                await StopAsync().ConfigureAwait(false);
                ReportFailure("Artwork status failed; restart the application to prepare it again");
                throw new IOException("Artwork status helper is unavailable", error);
            }
        }

        private sealed class RequestRefusedException : IOException
        {
            public RequestRefusedException(string message) : base(message) { }
        }

        private static long Count(JsonElement row, string name)
        {
            long value = row.GetProperty(name).GetInt64();
            return value >= 0 ? value : throw new IOException("Negative artwork usage");
        }

        private static async Task<string> ReadLine(Stream input, int maximum, CancellationToken cancellation)
        {
            byte[] bytes = new byte[maximum], single = new byte[1];
            int count = 0;
            while (count < maximum)
            {
                if (await input.ReadAsync(single, cancellation).ConfigureAwait(false) == 0)
                    throw new EndOfStreamException("Artwork status helper closed its output");
                if (single[0] == 10) return new UTF8Encoding(false, true).GetString(bytes, 0, count);
                bytes[count++] = single[0];
            }
            throw new IOException("Artwork status reply exceeds protocol bound");
        }

        private static async Task<string> DrainErrors(Stream input, CancellationToken cancellation)
        {
            using var saved = new MemoryStream();
            byte[] chunk = new byte[4096];
            try
            {
                int count;
                while ((count = await input.ReadAsync(chunk, cancellation).ConfigureAwait(false)) != 0)
                {
                    int keep = Math.Min(count, 16384 - (int)saved.Length);
                    if (keep > 0) saved.Write(chunk, 0, keep);
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
            return Encoding.UTF8.GetString(saved.ToArray());
        }

        public Task StopAsync()
        {
            lock (stopGate) return stop ??= Task.Run(StopCore);
        }

        private async Task StopCore()
        {
            lock (stateGate) { retiring = true; Volatile.Write(ref ready, 0); }
            try
            {
                if (!child.HasExited) child.Kill(entireProcessTree: true);
                if (!child.WaitForExit(5000)) ReportFailure("Artwork status helper exceeded its shutdown deadline");
            }
            catch (Exception error)
            {
                ReportFailure("Artwork status shutdown failed: " + error.Message);
                try { if (!child.HasExited) child.Kill(); child.WaitForExit(2000); } catch { }
            }
            finally
            {
                pipes.Cancel();
                child.Exited -= Exited;
                try { child.StandardInput.Close(); } catch (IOException) { }
                try { child.StandardOutput.Close(); } catch (IOException) { }
                try { child.StandardError.Close(); } catch (IOException) { }
                try { await errors.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (Exception)
                {
                    _ = errors.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
                child.Dispose(); pipes.Dispose();
            }
        }
    }
}
