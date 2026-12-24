// SPDX-License-Identifier: MIT
// The I/O task owns a single bounded read-only Memento database worker. No Godot
// objects or gameplay state are read off the main thread, and no DB is copied.
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

public sealed class EnhancedDictionaryTag
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Notes { get; set; } = "";
    public int Order { get; set; }
    public int Score { get; set; }
}

public sealed class EnhancedDictionaryFrequency
{
    public long DictionaryId { get; set; }
    public string Dictionary { get; set; } = "";
    public string Display { get; set; } = "";
    public JsonElement Value { get; set; }
}

public sealed class EnhancedDictionaryPitch
{
    public long DictionaryId { get; set; }
    public string Dictionary { get; set; } = "";
    public string Reading { get; set; } = "";
    public int[] Positions { get; set; } = Array.Empty<int>();
    public JsonElement Data { get; set; }
}

public sealed class EnhancedDictionaryEntry
{
    // Optional on legacy worker frames. Each shorter-prefix card mines only
    // its own original surface, measured in the same UTF-16 units as C# text.
    public string MatchedText { get; set; }
    public int? MatchedLength { get; set; }
    public string Expression { get; set; } = "";
    public string Reading { get; set; } = "";
    public string Dictionary { get; set; } = "";
    public long DictionaryId { get; set; }
    public long Score { get; set; }
    public long Sequence { get; set; }
    public string[] Tags { get; set; } = Array.Empty<string>();
    public EnhancedDictionaryTag[] TagDetails { get; set; } = Array.Empty<EnhancedDictionaryTag>();
    public JsonElement Glossary { get; set; }
    public string[] GlossaryText { get; set; } = Array.Empty<string>();
    public string[] Deinflections { get; set; } = Array.Empty<string>();
    public EnhancedDictionaryFrequency[] Frequencies { get; set; } = Array.Empty<EnhancedDictionaryFrequency>();
    public EnhancedDictionaryPitch[] Pitch { get; set; } = Array.Empty<EnhancedDictionaryPitch>();
}

public sealed class EnhancedLookupResult
{
    public string Query { get; set; } = "";
    public string MatchedText { get; set; } = "";
    // UTF-16 units, matching C# substring offsets (including supplementary kanji).
    public int MatchedLength { get; set; }
    public EnhancedDictionaryEntry[] Entries { get; set; } = Array.Empty<EnhancedDictionaryEntry>();
    public string Error { get; set; } = "";
    public bool DeinflectionAvailable { get; set; }
    public bool Truncated { get; set; }
}

public sealed class EnhancedDictionaryService : IDisposable
{
    private const string Schema = "wa2.enhanced-dictionary.v1";
    private const int MaximumFrameCharacters = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string workspace, uv, databasePath, deconjugationDataPath;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly object processGate = new();
    private readonly CancellationTokenSource lifetime = new();
    private Process process;
    private bool disposed;
    private long nextId;
    private string standardError = "";
    private string workerFailure;
    private Task shutdown;
    private readonly char[] readBuffer = new char[4096];
    private int readAt, readCount;

    public EnhancedDictionaryService(string workspace, string uv = "uv", string databasePath = null,
        string deconjugationDataPath = null)
    {
        this.workspace = Path.GetFullPath(workspace ?? throw new ArgumentNullException(nameof(workspace)));
        this.uv = string.IsNullOrWhiteSpace(uv) ? "uv" : uv;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        this.databasePath = databasePath ?? Path.Combine(home, "Library", "Preferences", "memento", "dictionaries.sqlite");
        this.deconjugationDataPath = deconjugationDataPath ?? Path.Combine(home, "Library", "Application Support",
            "WA2 Native", "enhanced", "lookup", "memento-deconjugation-v1.json");
    }

    public Task<EnhancedLookupResult> LookupAsync(string text, CancellationToken cancellationToken = default)
        => Task.Run(() => LookupCoreAsync(text, cancellationToken), cancellationToken);

    public Task WarmupAsync() => Task.Run(async () =>
    {
        try
        {
            await serial.WaitAsync(lifetime.Token).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                await EnsureWorkerAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception error) { workerFailure = "Dictionary preparation: " + error.Message; StopWorker(); }
            finally { serial.Release(); }
        }
        catch (OperationCanceledException) { }
    });

    private async Task<EnhancedLookupResult> LookupCoreAsync(string text, CancellationToken cancellationToken)
    {
        if (text == null || text.Length > 512)
            return new EnhancedLookupResult { Error = "Lookup text must be at most 512 characters" };
        using var admission = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        await serial.WaitAsync(admission.Token).ConfigureAwait(false);
        // Once sent, drain the bounded response even if its popup closes. Killing
        // that healthy process would make the next hover spawn another worker.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        linked.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            if (workerFailure != null) return new EnhancedLookupResult { Error = workerFailure };
            Process child = await EnsureWorkerAsync(linked.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            long id = Interlocked.Increment(ref nextId);
            string request = JsonSerializer.Serialize(new { op = "lookup", id, text });
            await child.StandardInput.WriteLineAsync(request.AsMemory(), linked.Token).ConfigureAwait(false);
            await child.StandardInput.FlushAsync(linked.Token).ConfigureAwait(false);
            string line = await ReadFrameAsync(child.StandardOutput, linked.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 64 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || op.GetString() != "result" ||
                !root.TryGetProperty("id", out var responseId) || responseId.ValueKind != JsonValueKind.Number ||
                !responseId.TryGetInt64(out long value) || value != id ||
                !root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Dictionary response did not match the current request");
            cancellationToken.ThrowIfCancellationRequested();
            return result.Deserialize<EnhancedLookupResult>(JsonOptions)
                ?? throw new InvalidDataException("Dictionary response was empty");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !linked.IsCancellationRequested)
        {
            // No request was sent, or its complete matching reply was drained.
            throw;
        }
        catch (OperationCanceledException)
        {
            StopWorker();
            if (lifetime.IsCancellationRequested) throw;
            workerFailure = "Dictionary lookup timed out";
            return new EnhancedLookupResult { Error = "Dictionary lookup timed out" };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or
            InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException)
        {
            StopWorker();
            workerFailure = "Dictionary lookup: " + error.Message;
            return new EnhancedLookupResult { Error = workerFailure };
        }
        finally { serial.Release(); }
    }

    private async Task<Process> EnsureWorkerAsync(CancellationToken cancellationToken)
    {
        Process existing;
        lock (processGate) existing = process;
        if (existing != null && !existing.HasExited) return existing;
        StopWorker();
        string script = Path.Combine(workspace, "tools", "enhanced_lookup_worker.py");
        if (!File.Exists(script)) throw new FileNotFoundException("Dictionary worker is unavailable", script);
        var start = new ProcessStartInfo(uv) { UseShellExecute = false, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = workspace };
        foreach (string arg in new[] { "run", "--offline", "--python", "3.13.5", "--script", script,
            "--database", databasePath, "--deconjugation-data", deconjugationDataPath }) start.ArgumentList.Add(arg);
        Process child = Process.Start(start) ?? throw new IOException("Dictionary worker could not start");
        bool accepted = false;
        try
        {
            lock (processGate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                process = child; accepted = true;
                standardError = ""; readAt = readCount = 0;
            }
            child.ErrorDataReceived += (_, args) =>
            {
                if (args.Data == null) return;
                lock (processGate) { if (ReferenceEquals(process, child) && standardError.Length < 4096) standardError += args.Data[..Math.Min(args.Data.Length, 400)] + "\n"; }
            };
            child.BeginErrorReadLine();
            string line = await ReadFrameAsync(child.StandardOutput, cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("op", out var op) || op.ValueKind != JsonValueKind.String || op.GetString() != "ready" ||
                !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String || schema.GetString() != Schema)
                throw new InvalidDataException("Dictionary worker protocol mismatch");
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind != JsonValueKind.String) throw new InvalidDataException("Invalid dictionary preparation response");
                if (!string.IsNullOrEmpty(error.GetString())) throw new IOException(error.GetString());
            }
            return child;
        }
        catch { if (!accepted) StopChild(child); throw; }
    }

    private async Task<string> ReadFrameAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var value = new StringBuilder();
        while (true)
        {
            if (readAt == readCount)
            {
                readCount = await reader.ReadAsync(readBuffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                readAt = 0;
                if (readCount == 0) throw new IOException("Dictionary worker closed unexpectedly");
            }
            int end = Array.IndexOf(readBuffer, '\n', readAt, readCount - readAt);
            int count = (end < 0 ? readCount : end) - readAt;
            if (value.Length + count > MaximumFrameCharacters) throw new InvalidDataException("Oversized dictionary response");
            value.Append(readBuffer, readAt, count); readAt += count;
            if (end >= 0) { readAt++; return value.ToString(); }
        }
    }

    private void StopWorker()
    {
        Process child;
        lock (processGate)
        {
            child = process; process = null; readAt = readCount = 0;
        }
        StopChild(child);
    }
    private static void StopChild(Process child)
    {
        if (child == null) return;
        try { if (!child.HasExited) child.Kill(entireProcessTree: true); child.WaitForExit(2000); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { child.Dispose(); }
    }

    public Task ShutdownAsync()
    {
        TaskCompletionSource<bool> completion;
        lock (processGate)
        {
            if (shutdown != null) return shutdown;
            disposed = true;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            shutdown = completion.Task;
            _ = shutdown.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
        }
        lifetime.Cancel();
        _ = Task.Run(async () => {
            try
            {
                if (!await serial.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false))
                    throw new TimeoutException("Dictionary worker did not finish its canceled request");
                try { StopWorker(); } finally { serial.Release(); }
                completion.TrySetResult(true);
            }
            catch (Exception error) { completion.TrySetException(error); }
        });
        // A lookup can still be unwinding its serial finally. Do not dispose its
        // semaphore or token source until that pending task has released them.
        return completion.Task;
    }
    public void Dispose() { _ = ShutdownAsync(); }
}
