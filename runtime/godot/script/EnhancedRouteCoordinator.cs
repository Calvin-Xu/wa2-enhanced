// SPDX-License-Identifier: MIT
// Chart jobs use a separate native engine and private profile. Only a validated
// arrival checkpoint and a bounded additive progress delta reach the live game.
using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using File = System.IO.File;

public partial class EnhancedRouteCoordinator : Node
{
    public sealed class Job
    {
        public int Version { get; set; } = 1;
        public EnhancedRouteCatalog.JumpRequest Request { get; set; }
        public string SourceProfileRoot { get; set; }
        public string SourceSysSha256 { get; set; }
        public string ComponentDataPath { get; set; }
        public string SourceComponent { get; set; }
    }
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public static string PrepareDirectory { get; private set; }
    public static string ArrivalDirectory { get; private set; }
    public static bool IsPreparation => PrepareDirectory != null;
    public static bool GameplayBlocked => EnhancedRuntime.Available && !IsPreparation &&
        (EnhancedRouteChartOverlay.IsOpen || active?.applying == true);
    private static EnhancedRouteCoordinator active;
    private Process worker;
    private string jobDirectory;
    private Job job;
    private double poll;
    private bool preparing, applying, arrivalStarted;
    private Task copyTask;
    private readonly Stopwatch workerClock = new();
    private long cancelAt = -1;
    public static string ProfileRoot => EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir();

    internal static Job Configure(string directory, bool preparation)
    {
        Job value = ReadJob(directory);
        if (preparation) PrepareDirectory = Path.GetFullPath(directory);
        else ArrivalDirectory = Path.GetFullPath(directory);
        return value;
    }
    public static Job ReadJob(string directory)
    {
        directory = AbsoluteDirectory(directory);
        Job value = ReadJson<Job>(Path.Combine(directory, "request.json"), 64 << 10);
        if (value.Version != 1 || value.Request == null || value.Request.Component is not ("base" or "special") ||
            value.SourceComponent is not ("base" or "special") ||
            value.SourceSysSha256?.Length != 64) throw new InvalidDataException("Route job schema");
        string root = AbsoluteDirectory(value.SourceProfileRoot);
        string expected = Path.Combine(root, "enhanced", "routes", "jobs", Path.GetFileName(directory));
        if (directory != expected || !Guid.TryParseExact(Path.GetFileName(directory), "N", out _) ||
            !Directory.Exists(value.ComponentDataPath)) throw new InvalidDataException("Route job location");
        EnhancedRouteCatalog.Load().ValidateJumpRequest(value.Request);
        return value;
    }
    internal static string AbsoluteDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new InvalidDataException("Absolute route path required");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (PlayerProfile.CanonicalDirectory(full) != full) throw new InvalidDataException("Route path cannot traverse a link");
        return full;
    }
    internal static T ReadJson<T>(string path, int limit)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || info.Length < 2 || info.Length > limit)
            throw new InvalidDataException("Route record size or link");
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("Route record");
    }
    internal static byte[] ReadBounded(string path, int maximum)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || info.Length < 1 || info.Length > maximum)
            throw new InvalidDataException("Route payload size or link");
        return File.ReadAllBytes(path);
    }
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    internal static void CreateFile(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None);
        file.Write(bytes); file.Flush(true);
    }
    internal static void CreateJson(string path, object value) => CreateFile(path, JsonSerializer.SerializeToUtf8Bytes(value, Json));
    private static string CreateJobDirectory(string root)
    {
        string current = AbsoluteDirectory(root);
        foreach (string part in new[] { "enhanced", "routes", "jobs", Guid.NewGuid().ToString("N") })
        {
            current = AbsoluteDirectory(Path.Combine(current, part));
            if (new DirectoryInfo(current).LinkTarget != null) throw new InvalidDataException("Route directory link");
            Directory.CreateDirectory(current);
            AbsoluteDirectory(current);
        }
        return current;
    }

    public override void _Ready()
    {
        if (IsPreparation) return;
        active = this;
        EnhancedRouteCatalog.ResourceReader = ReadComponentResource;
        EnhancedRouteChartOverlay.JumpRequested += Start;
        EnhancedRouteChartOverlay.CancelRequested += Cancel;
    }
    public override void _ExitTree()
    {
        EnhancedRouteChartOverlay.JumpRequested -= Start;
        EnhancedRouteChartOverlay.CancelRequested -= Cancel;
        Cancel(); StopWorker();
        if (active == this) active = null;
    }
    public override void _Process(double delta)
    {
        var engine = Wa2EngineMain.Engine;
        if (!GodotObject.IsInstanceValid(engine) || engine.Prefs == null || engine.State == Wa2EngineMain.GameState.NONE) return;
        if (ArrivalDirectory != null && !arrivalStarted)
        {
            arrivalStarted = true;
            try { jobDirectory = ArrivalDirectory; job = ReadJob(jobDirectory); Apply(engine); }
            catch (Exception error) { ShowFailure(error); }
        }
        if (!preparing || copyTask != null && !copyTask.IsCompleted) return;
        if (copyTask != null)
        {
            Task copied = copyTask; copyTask = null;
            if (copied.IsFaulted) { ShowFailure(copied.Exception.GetBaseException()); return; }
            try { LaunchWorker(); } catch (Exception error) { ShowFailure(error); }
        }
        if ((poll += delta) < .25) return;
        poll = 0;
        try
        {
            if (worker == null) return;
            if (!worker.HasExited)
            {
                if (cancelAt >= 0 && workerClock.ElapsedMilliseconds-cancelAt > 10000)
                {
                    StopWorker(); preparing=false;
                    EnhancedRouteChartOverlay.SetStatus("キャンセルしました。",false,false); return;
                }
                bool started = File.Exists(Path.Combine(jobDirectory,"status.json"));
                if (workerClock.Elapsed > TimeSpan.FromMinutes(started ? 35 : 5))
                    throw new TimeoutException("移動先の準備が時間内に完了しませんでした。");
                return;
            }
            int code = worker.ExitCode; worker.Dispose(); worker = null;
            if (File.Exists(Path.Combine(jobDirectory,"cancel")))
            { preparing=false; EnhancedRouteChartOverlay.SetStatus("キャンセルしました。",false,false); return; }
            if (code != 0) throw new IOException("移動先を準備できませんでした。");
            ValidateReceipt();
            if (File.Exists(Path.Combine(jobDirectory,"cancel")))
            { preparing=false; EnhancedRouteChartOverlay.SetStatus("キャンセルしました。",false,false); return; }
            if (job.Request.Component != OS.GetEnvironment("WA2_TRIAL_COMPONENT"))
            {
                preparing = false;
                var args = EnhancedRuntime.RestartArguments(job.Request.Component).ToList();
                args.Add("--route-arrival"); args.Add(jobDirectory);
                OS.SetRestartOnExit(true, args.ToArray());
                TrialQuit.Request(this, "enhanced_route_component_switch");
            }
            else Apply(engine);
        }
        catch (Exception error) { ShowFailure(error); }
    }
    private void Start(EnhancedRouteCatalog.JumpRequest requested)
    {
        if (preparing || applying) return;
        try
        {
            var engine = Wa2EngineMain.Engine;
            if (!GodotObject.IsInstanceValid(engine) || engine.CoreFault != null) throw new InvalidOperationException("現在の場面から移動できません。");
            if(engine.State==Wa2EngineMain.GameState.GAME &&
                (engine.IsMoviePending || engine.WaitTimer.IsActive() || engine.ScreenFade.Active ||
                 engine.HasSceneAnimation || engine.Motion.Data.Transition || engine.Motion.AnyScriptMotion ||
                 engine.UiMgr.UiQueue.Count==0 || engine.UiMgr.UiQueue.Peek()!=engine.AdvMain ||
                 (engine.AdvMain.State!=Wa2AdvMain.AdvState.WAIT_CLICK && !engine.AdvMain.SelectMessageContainer.Visible)))
                throw new InvalidOperationException("場面の切り替えが終わってから移動してください。");
            var catalog = EnhancedRouteCatalog.Load();
            var request = catalog.ValidateJumpRequest(requested);
            request.InitialSystemFlags.Clear();
            if (!string.IsNullOrEmpty(request.RouteId))
                foreach (var pair in catalog.GetRoute(request.RouteId).HistoryRequirements)
                    request.InitialSystemFlags.Add(pair.Key, pair.Value);
            string root = AbsoluteDirectory(ProfileRoot), componentFolder = Path.Combine(root, request.Component);
            string data = ReadDataPath(componentFolder, request.Component);
            string directory = CreateJobDirectory(root);
            jobDirectory = directory;
            engine.SysSav?.Flush();
            byte[] system = File.Exists(Path.Combine(componentFolder, "save", "sys.sav"))
                ? ReadBounded(Path.Combine(componentFolder, "save", "sys.sav"), 0x26a000) : new byte[0x26a000];
            if (system.Length != 0x26a000) throw new InvalidDataException("System profile extent");
            job = new Job { Request=request, SourceProfileRoot=root, SourceSysSha256=Hash(system), ComponentDataPath=data,
                SourceComponent=OS.GetEnvironment("WA2_TRIAL_COMPONENT") };
            CreateJson(Path.Combine(directory, "request.json"), job);
            CreateFile(Path.Combine(directory, "source-system.sav"), system);
            // A private return point allows an unexpected apply failure to recover
            // without touching any numbered or quick-save slot.
            if (engine.State == Wa2EngineMain.GameState.GAME)
                engine.GameSav.SaveChartCheckpoint(Path.Combine(directory, "return.sav"));
            preparing = true;
            EnhancedRouteChartOverlay.SetStatus("移動先を準備しています…", true, true);
            copyTask = Task.Run(() =>
            {
                string target = Path.Combine(directory, "profile", request.Component);
                Directory.CreateDirectory(Path.Combine(target, "save"));
                CreateFile(Path.Combine(target, "save", "sys.sav"), system);
                CreateJson(Path.Combine(target, "profile.json"), new { schema=PlayerProfile.Schema,
                    component=request.Component, data_directory=data });
            });
        }
        catch (Exception error) { ShowFailure(error); }
    }
    private void LaunchWorker()
    {
        if (File.Exists(Path.Combine(jobDirectory, "cancel")))
        { preparing=false; EnhancedRouteChartOverlay.SetStatus("キャンセルしました。",false,false); return; }
        var info = new ProcessStartInfo(OS.GetExecutablePath()) { UseShellExecute=false,
            RedirectStandardOutput=true, RedirectStandardError=true, CreateNoWindow=true };
        info.ArgumentList.Add("--headless"); info.ArgumentList.Add("--audio-driver"); info.ArgumentList.Add("Dummy");
        if (OS.HasFeature("editor"))
        { info.ArgumentList.Add("--path"); info.ArgumentList.Add(ProjectSettings.GlobalizePath("res://")); }
        info.ArgumentList.Add("--"); info.ArgumentList.Add("--route-prepare"); info.ArgumentList.Add(jobDirectory);
        worker = new Process { StartInfo=info };
        // Drain both streams asynchronously with a finite retained log budget.
        var output = new StringBuilder(); object gate = new();
        void Line(object sender, DataReceivedEventArgs e)
        { if (e.Data != null) lock (gate) if (output.Length < 256 * 1024) output.AppendLine(e.Data); }
        worker.OutputDataReceived += Line; worker.ErrorDataReceived += Line;
        worker.EnableRaisingEvents=true;
        worker.Exited += (_,_) => { lock(gate) try { File.WriteAllText(Path.Combine(jobDirectory,"worker.log"),output.ToString()); } catch { } };
        if (!worker.Start()) throw new IOException("Route preparation process could not start");
        workerClock.Restart(); cancelAt=-1;
        worker.BeginOutputReadLine(); worker.BeginErrorReadLine();
    }
    private EnhancedRoutePreparationWorker.Receipt ValidateReceipt()
    {
        var receipt = ReadJson<EnhancedRoutePreparationWorker.Receipt>(Path.Combine(jobDirectory, "receipt.json"), 4 << 20);
        if (!receipt.Success || receipt.Version!=1 || receipt.Status!="ready" || receipt.Error!=null ||
            receipt.RequestId != job.Request.RequestId || receipt.Component!=job.Request.Component ||
            receipt.ChoiceCount!=job.Request.ChoicePrefix.Length || receipt.TargetScript!=job.Request.TargetScript ||
            receipt.TargetChoiceOffset!=job.Request.TargetChoiceOffset || receipt.Depth<1 || receipt.Depth>64 ||
            receipt.TargetCursor!=(job.Request.TargetChoiceOffset.HasValue ? job.Request.TargetChoiceOffset.Value+8 : job.Request.TargetLabelZeroOffset) ||
            receipt.InitialSystemSha256!=job.SourceSysSha256 || receipt.SystemWrites==null ||
            receipt.AppliedInitialSystemFlags==null || receipt.AppliedInitialSystemFlags.Count!=job.Request.InitialSystemFlags.Count ||
            job.Request.InitialSystemFlags.Any(p=>!receipt.AppliedInitialSystemFlags.TryGetValue(p.Key,out int v)||v!=p.Value) ||
            Hash(ReadBounded(Path.Combine(jobDirectory,"checkpoint.sav"),8<<20)) != receipt.CheckpointSha256 ||
            Hash(ReadBounded(Path.Combine(jobDirectory,"initial-system.sav"),0x26a000)) != job.SourceSysSha256 ||
            Hash(ReadBounded(Path.Combine(jobDirectory,"profile",job.Request.Component,"save","sys.sav"),0x26a000)) != receipt.SystemSha256)
            throw new InvalidDataException("移動先の検証に失敗しました。");
        return receipt;
    }
    private void Apply(Wa2EngineMain engine)
    {
        applying = true;
        byte[] originalSystem=null;
        Wa2GameSav.PreparedLoad rollback=null;
        bool changedScene=false;
        try
        {
            if(File.Exists(Path.Combine(jobDirectory,"applied.json")))throw new InvalidDataException("This route arrival was already applied");
            var receipt = ValidateReceipt();
            if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") != job.Request.Component ||
                AbsoluteDirectory(ProfileRoot) != job.SourceProfileRoot) throw new InvalidDataException("Route arrival component/profile differs");
            string checkpoint = Path.Combine(jobDirectory,"checkpoint.sav");
            var prepared = engine.GameSav.PrepareChartCheckpoint(checkpoint);
            bool closingContext=!string.IsNullOrEmpty(job.Request.RouteId) &&
                EnhancedRouteCatalog.Load().GetRoute(job.Request.RouteId).Chapter=="CC";
            if(prepared.Core.State.RouteFirstClosingPass!=closingContext)
                throw new InvalidDataException("Route checkpoint history context differs");
            var frame = prepared.Core.State.Frames[0];
            if (frame.Name != job.Request.TargetScript || prepared.Core.State.Frames.Length != receipt.Depth ||
                frame.BinaryHash != job.Request.TargetBinaryHash || frame.TextHash != job.Request.TargetTextHash ||
                (job.Request.TargetChoiceOffset.HasValue
                    ? frame.Command?.Function != 209 || frame.Command.Result != null || frame.Cursor != job.Request.TargetChoiceOffset.Value + 8
                    : frame.Command != null || frame.Cursor != job.Request.TargetLabelZeroOffset))
                throw new InvalidDataException("Route checkpoint destination differs");
            engine.SysSav.Flush();
            string systemPath=Path.Combine(engine.SavPath,"sys.sav");
            byte[] live=ReadBounded(systemPath,0x26a000), before=ReadBounded(Path.Combine(jobDirectory,"initial-system.sav"),0x26a000),
                after=ReadBounded(Path.Combine(jobDirectory,"profile",job.Request.Component,"save","sys.sav"),0x26a000);
            var writes = receipt.SystemWrites.Select(w => new EnhancedRouteProgress.SystemWrite {
                Sequence=w.Sequence,Index=w.Index,Before=w.Before,Value=w.Value,Origin=w.Origin,
                Script=w.Script,Cursor=w.Cursor,Function=w.Function,ChoiceSiteId=w.ChoiceSiteId }).ToArray();
            var merged = EnhancedRouteProgress.Merge(job.Request.Component, live, before, after, writes,
                job.Request.InitialSystemFlags);
            CreateFile(Path.Combine(jobDirectory,"arrival-system-before.sav"),live);
            originalSystem=live;
            string restore=Path.Combine(jobDirectory,"return.sav");
            if(File.Exists(restore) && job.SourceComponent==job.Request.Component)
                rollback=engine.GameSav.PrepareChartCheckpoint(restore);
            // Both full scene preflight and progress validation finish first.
            changedScene=true;
            engine.UiMgr.OpenGame();
            engine.GameSav.ApplyLoad(prepared);
            if (!job.Request.TargetChoiceOffset.HasValue)
            {
                engine.AdvMain.State=Wa2AdvMain.AdvState.END;
                engine.AdvMain.Hide();
            }
            PublishSystem(engine,merged.Bytes);
            if(job.Request.TargetChoiceOffset.HasValue)engine.ShowSelectMessage();
            CreateJson(Path.Combine(jobDirectory,"applied.json"),new { job.Request.RequestId,
                system_before=Hash(live),system_after=Hash(merged.Bytes),checkpoint=receipt.CheckpointSha256,
                time=DateTimeOffset.UtcNow, numbered_saves_untouched=true });
            preparing=false; EnhancedRouteChartOverlay.NotifyJumpSucceeded();
        }
        catch
        {
            if(changedScene)
            {
                // This token was fully validated before mutation. A failed
                // destination host cannot prevent restoration of that token.
                if(rollback!=null)
                    try { engine.RecoverRouteScene(rollback); }
                    catch(Exception recovery) { GD.PushError("Route scene recovery: "+recovery.Message); }
                else try { engine.RecoverRouteScene(null); } catch { }
                // Restoring a scene can itself observe BGM. Restore the exact
                // original bank last, including after any partially written SYS.
                if(originalSystem!=null)
                {
                    PublishSystem(engine,originalSystem);
                    // Choice eligibility belongs to the restored progress bank,
                    // not the bank present while rebuilding the rollback scene.
                    if(rollback!=null && engine.Script?.Command?.Function==209 &&
                        engine.Script.Command.Result==null) engine.ShowSelectMessage();
                }
            }
            throw;
        }
        finally { applying=false; }
    }
    private static void PublishSystem(Wa2EngineMain engine,byte[] bytes)
    {
        if(bytes.Length!=0x26a000)throw new InvalidDataException("Route SYS publication extent");
        string path=Path.Combine(engine.SavPath,"sys.sav"), pending=path+".route-"+Guid.NewGuid().ToString("N");
        CreateFile(pending,bytes);
        engine.SysSav.Close();
        try { File.Move(pending,path,true); }
        finally
        {
            engine.SysSav=Godot.FileAccess.Open(path,Godot.FileAccess.ModeFlags.ReadWrite)
                ?? throw new IOException("Cannot reopen route progress");
        }
    }
    private void Cancel()
    {
        if (!preparing || jobDirectory==null) return;
        try { File.WriteAllText(Path.Combine(jobDirectory,"cancel"), "cancel"); } catch { }
        if(cancelAt<0)cancelAt=workerClock.ElapsedMilliseconds;
        // The worker observes cancellation between bounded batches and closes
        // only its own private profile. Do not start another job until it exits.
        EnhancedRouteChartOverlay.SetStatus("キャンセルしています…",true,false);
    }
    private void ShowFailure(Exception error)
    {
        StopWorker();
        preparing=false; applying=false;
        GD.PushWarning("Route jump: "+error.Message);
        if (!EnhancedRouteChartOverlay.IsOpen && GodotObject.IsInstanceValid(Wa2EngineMain.Engine))
            EnhancedRouteChartOverlay.Open(this,Wa2EngineMain.Engine);
        EnhancedRouteChartOverlay.SetStatus("移動できませんでした。"+error.Message,false,false);
    }
    private void StopWorker()
    {
        var owned=worker; worker=null;
        if(owned==null)return;
        try { if(!owned.HasExited)owned.Kill(entireProcessTree:true); }
        catch(InvalidOperationException) { }
        finally { owned.Dispose(); workerClock.Stop(); }
    }

    private static string ReadDataPath(string componentFolder,string component)
    {
        using var doc=JsonDocument.Parse(ReadBounded(Path.Combine(componentFolder,"profile.json"),16384));
        var r=doc.RootElement;
        if(r.GetProperty("schema").GetString()!=PlayerProfile.Schema || r.GetProperty("component").GetString()!=component)
            throw new InvalidDataException("Component profile metadata");
        string path=AbsoluteDirectory(r.GetProperty("data_directory").GetString());
        if(!Directory.Exists(path))throw new DirectoryNotFoundException("ゲームのインストール先が見つかりません。");
        return path;
    }
    private static byte[] ReadComponentResource(string component,string name)
    {
        if (component==OS.GetEnvironment("WA2_TRIAL_COMPONENT"))return Wa2Resource.LoadFileBuffer(name);
        if (component is not ("base" or "special") || name.Length>80 || name.Contains('/') || name.Contains('\\') ||
            !(name.EndsWith(".bnr") || name.EndsWith(".txt")))throw new InvalidDataException("Route resource name");
        string root=ReadDataPath(Path.Combine(ProfileRoot,component),component), archive=Path.Combine(root,"script.pak");
        using var stream=new FileStream(archive,FileMode.Open,System.IO.FileAccess.Read,FileShare.Read);
        using var reader=new BinaryReader(stream,Encoding.ASCII,true);
        if(reader.ReadUInt32()!=0x5041434b)throw new InvalidDataException("Route script archive");
        reader.ReadUInt64();uint count=reader.ReadUInt32();
        if(count>100000 || 16L+count*44>stream.Length)throw new InvalidDataException("Route archive table");
        for(int i=0;i<count;i++)
        {
            stream.Position=16L+i*44;uint crypted=reader.ReadUInt32();
            string candidate=Encoding.ASCII.GetString(reader.ReadBytes(24)).TrimEnd('\0').ToLowerInvariant();
            reader.ReadUInt64();uint offset=reader.ReadUInt32(),size=reader.ReadUInt32();
            if(candidate!=name)continue;
            var info=new FileInfo(archive);
            return Wa2Resource.ReadFrozenFileBuffer(new EnhancedOriginalResources.Descriptor(name,archive,offset,size,crypted,
                stream.Length,info.LastWriteTimeUtc.Ticks),4<<20);
        }
        throw new FileNotFoundException("Route script member missing");
    }
}
