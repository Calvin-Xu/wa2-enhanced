// Independently authored from bounded original zoom/VM/image measurements.
// Logical updates are supplied by the host; original wall-clock cadence remains
// unverified. Rotation and transition save continuity remain separate work.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;

public sealed class TrialMotion
{
    public const bool Enabled = true;
    public sealed class PanState
    {
        public bool Active {get;set;}
        public int[] Initial {get;set;}=new int[2];
        public int[] Target {get;set;}=new int[2];
        public int[] Center {get;set;}=new int[2];
        public float[] Position {get;set;}=new float[2];
        public int Elapsed {get;set;}
        public int Duration {get;set;}
        public int Curve {get;set;}
    }
    public sealed class Slot
    {
        public bool Active {get;set;}
        public float[] Initial {get;set;}=new[]{1f,1f};
        public float[] Target {get;set;}=new[]{1f,1f};
        public float[] Scale {get;set;}=new[]{1f,1f};
        public float[] Pivot {get;set;}=new[]{640f,360f};
        public float[] AppliedPivot {get;set;}=new[]{640f,360f};
        public int Elapsed {get;set;}
        public int Duration {get;set;}
        public int Curve {get;set;}
        public PanState Pan {get;set;}=new();
    }
    public sealed class Snapshot
    {
        public int Selected {get;set;}
        public int Current {get;set;}
        public Slot[] Slots {get;set;}=new[]{new Slot(),new Slot()};
        public int PauseFlag {get;set;}
        public int PauseThreshold {get;set;}
        public int PauseCounter {get;set;}
        public bool Transition {get;set;}
    }
    public sealed class SaveEnvelope
    {
        public Snapshot Motion {get;set;}
        public uint[] PendingScripts {get;set;}
    }
    public Snapshot Data {get;private set;}=new();
    private Wa2Image nextTarget;
    private readonly List<WeakReference<Animator>> legacyPans=new();
    public bool AnyZoom=>Data.Slots.Any(s=>s.Active);
    public bool AnyPan=>Data.Slots.Any(s=>s.Pan.Active);
    private bool AnyLegacyPan=>legacyPans.Any(w=>w.TryGetTarget(out var a)&&a.IsActive());
    public bool AnyScriptMotion=>AnyZoom||AnyPan||AnyLegacyPan;
    public void TrackLegacyPan(Animator animator)
    {legacyPans.RemoveAll(w=>!w.TryGetTarget(out var a)||!a.IsActive());legacyPans.Add(new(animator));}
    public void Reset(){Data=new();nextTarget=null;legacyPans.Clear();}
    public void Seed(int selected,Vector2 scale)
    {
        Reset();Data.Selected=Data.Current=selected;
        Data.Slots[selected].Initial=Data.Slots[selected].Target=Data.Slots[selected].Scale=new[]{scale.X,scale.Y};
    }
    public static float Curve(int code,double t)=>(float)(code switch {
        1=>t*t,2=>1-(1-t)*(1-t),3=>t<.5?2*t*t:1-2*(1-t)*(1-t),
        4=>t<.5?2*t-2*t*t:.5+2*(t-.5)*(t-.5),_=>t});
    public static int EffectiveDuration(int raw,int rate=60)
    {
        if(raw < -2)throw new NotSupportedException("Unmeasured negative zoom duration: "+raw);
        return raw<0 ? (int)((-raw)*rate/4.0) : (int)((double)raw*rate/60);
    }
    public void StartZoom(Vector2 target,int duration,int curve,Vector2 pivot)
    {
        if(!Enabled)return;
        _=EffectiveDuration(duration);
        if(!float.IsFinite(target.X)||!float.IsFinite(target.Y))throw new InvalidDataException("Nonfinite zoom");
        var s=Data.Slots[Data.Selected];s.Initial=(float[])s.Scale.Clone();
        s.Target=new[]{target.X,target.Y};s.Duration=duration;s.Curve=curve;s.Pivot=new[]{pivot.X,pivot.Y};
        s.Elapsed=0;s.Active=true;
    }
    public void SeedPan(Vector2 offset,Vector2 size)
    {
        var p=new PanState {Center=new[]{(int)((1280-size.X)/2),(int)((720-size.Y)/2)}};
        p.Initial=new[]{(int)offset.X+p.Center[0],(int)offset.Y+p.Center[1]};
        p.Target=(int[])p.Initial.Clone();p.Position=p.Initial.Select(v=>(float)v).ToArray();
        Data.Slots[Data.Selected].Pan=p;
    }
    public void StartPan(Vector2I target,int duration,int curve)
    {
        if(!Enabled)return;_=EffectiveDuration(duration);
        var p=Data.Slots[Data.Selected].Pan;
        if(p.Active)
        {
            if(p.Duration<=0)throw new NotSupportedException("Pan interruption with nonpositive raw duration is unmeasured");
            // The original resamples against the raw duration, even when the
            // update-rate conversion differs, and truncates to signed int32.
            float q=Curve(p.Curve,(float)((double)p.Elapsed/p.Duration));
            p.Initial=new[]{(int)(p.Initial[0]+((double)p.Target[0]-p.Initial[0])*q),
                            (int)(p.Initial[1]+((double)p.Target[1]-p.Initial[1])*q)};
        }
        p.Target=new[]{target.X+p.Center[0],target.Y+p.Center[1]};
        p.Duration=duration;p.Curve=curve;p.Elapsed=0;p.Active=true;
    }
    public void Pause(int flag,int threshold)
    {
        if(!Enabled)return;
        if(AnyLegacyPan)throw new NotSupportedException("StopSZR with legacy pan requires a measured pan implementation");
        Data.PauseFlag=flag;Data.PauseThreshold=threshold;Data.PauseCounter=0;
    }
    public void Step(Wa2EngineMain e=null,int rate=60,int mode=0)
    {
        if(!Enabled||mode==5||mode==6)return;
        if(Data.PauseFlag!=0)
        {
            if(++Data.PauseCounter<Data.PauseThreshold)return;
            Data.PauseFlag=Data.PauseThreshold=Data.PauseCounter=0;
        }
        foreach(var s in Data.Slots)
        {
            var p=s.Pan;
            if(p.Active)
            {
                int length=EffectiveDuration(p.Duration,rate);p.Elapsed++;
                if(p.Elapsed>=length){p.Initial=(int[])p.Target.Clone();p.Position=p.Target.Select(v=>(float)v).ToArray();p.Active=false;}
                else
                {
                    float q=Curve(p.Curve,(float)((double)p.Elapsed/length));
                    p.Position=new[]{(float)(p.Initial[0]+((double)p.Target[0]-p.Initial[0])*q),
                                     (float)(p.Initial[1]+((double)p.Target[1]-p.Initial[1])*q)};
                }
            }
            if(!s.Active)continue;
            int duration=EffectiveDuration(s.Duration,rate);s.Elapsed++;
            if(s.Elapsed>=duration)
            {s.Scale=(float[])s.Target.Clone();s.Initial=(float[])s.Target.Clone();s.Active=false;}
            else
            {
                float q=Curve(s.Curve,(double)s.Elapsed/duration);
                s.Scale=new[]{(float)(s.Initial[0]+((double)s.Target[0]-s.Initial[0])*q),
                              (float)(s.Initial[1]+((double)s.Target[1]-s.Initial[1])*q)};
            }
            s.AppliedPivot=(float[])s.Pivot.Clone();
        }
        if(e!=null)Apply(e);
    }
    public void BeginImage(Wa2EngineMain e,Wa2Image target,Vector2 scale,Vector2 size)
    {
        if(!Enabled)return;
        Data.Current=Data.Selected;Data.Selected^=1;
        Data.Slots[Data.Selected]=new Slot {Initial=new[]{scale.X,scale.Y},Target=new[]{scale.X,scale.Y},Scale=new[]{scale.X,scale.Y}};
        SeedPan(e.BgInfo.Offset,size);
        Data.Transition=true;nextTarget=target;Apply(e);
    }
    public void CompleteImage(Wa2EngineMain e)
    {
        if(!Enabled)return;
        Data.Current=Data.Selected;Data.Transition=false;nextTarget=null;Apply(e);
    }
    public static void AppendBackground(Tween tween,Animator animator,Wa2Image image,int style,double duration,Action finish)
    {
        var weakTween=new WeakReference<Tween>(tween);
        var weakAnimator=new WeakReference<Animator>(animator);
        bool completed=false;
        tween.TweenMethod(Callable.From<float>(_=>{
            if(completed)return;
            if(!weakTween.TryGetTarget(out var current))throw new InvalidOperationException("Background tween lifetime");
            double progress=duration>0?current.GetTotalElapsedTime()/duration:1;
            if(style>=0)TrialPattern.Apply(image,style,progress);
            else image.SetBlend((float)Math.Clamp(progress,0,1));
            // The original completes on the duration update. Godot's separate
            // callback boundary can be one step later after float conversion.
            if(progress>=1)
            {
                completed=true;finish();
                if(weakAnimator.TryGetTarget(out var owner))owner.Wait=false;
            }
        }),0f,1f,duration);
    }
    private static Vector2 Vec(float[] v)=>new(v[0],v[1]);
    public static Vector2 Offset(PanState p)=>new(p.Position[0]-p.Center[0],p.Position[1]-p.Center[1]);
    public void Apply(Wa2EngineMain e)
    {
        if(!Enabled)return;
        var current=Data.Slots[Data.Current];var selected=Data.Slots[Data.Selected];
        if(!e.ApplyImagePresentationMotion(Vec(current.Scale),Vec(current.AppliedPivot),Offset(current.Pan),
            Vec(selected.Scale),Vec(selected.AppliedPivot),Offset(selected.Pan)))
        {
            e.BgTexture.SetCurScale(Vec(current.Scale));(e.BgTexture.Material as ShaderMaterial).SetShaderParameter("cur_pivot",Vec(current.AppliedPivot));
            e.BgTexture.SetCurOffset(Offset(current.Pan));
            if(Data.Transition&&nextTarget!=null)
            {nextTarget.SetNextScale(Vec(selected.Scale));nextTarget.SetNextOffset(Offset(selected.Pan));(nextTarget.Material as ShaderMaterial).SetShaderParameter("next_pivot",Vec(selected.AppliedPivot));}
        }
        e.BgInfo.Scale=Vec(selected.Scale);e.BgInfo.Offset=Offset(selected.Pan);
    }
    public bool Poll(Wa2Script script)
    {
        uint id=script.TrialPendingMotion;
        if(id==0)return false;
        bool active=id==213?AnyZoom||AnyPan||AnyLegacyPan:Data.Transition;
        if(!active){script.TrialPendingMotion=0;script.PushInt(5,3,0);}
        // Completion still ends this interpreter pump, as the original does.
        return true;
    }
    private static List<Wa2Var> Take(List<Wa2Var> operands,int count)
    {
        if(operands.Count<count)throw new InvalidDataException("Motion argument underflow");
        return operands.GetRange(operands.Count-count,count);
    }
    private static void Consume(List<Wa2Var> operands,int count,bool result)
    {
        operands.RemoveRange(operands.Count-count,count);
        if(result)operands.Add(Wa2Var.CreateEmpty());
    }
    public static bool Zoom(Wa2EngineMain e,List<Wa2Var> args)
    {
        var a=Take(args,7);e.Motion.StartZoom(new Vector2((float)a[0].Get(),(float)a[1].Get()),a[2].Get(),a[3].Get(),new Vector2(a[4].Get(),a[5].Get()));
        Consume(args,7,true);return true;
    }
    public static bool Pan(Wa2EngineMain e,List<Wa2Var> args)
    {
        var a=Take(args,5);e.Motion.StartPan(new Vector2I(a[0].Get(),a[1].Get()),a[2].Get(),a[3].Get());
        Consume(args,5,true);return true;
    }
    public static bool Wait(Wa2EngineMain e,List<Wa2Var> args)
    {
        if(e.Motion.AnyZoom||e.Motion.AnyPan||e.Motion.AnyLegacyPan)e.Script.TrialPendingMotion=213;
        else Consume(args,0,true);
        return false;
    }
    public static bool Stop(Wa2EngineMain e,List<Wa2Var> args)
    {
        var a=Take(args,2);e.Motion.Pause(a[0].Get(),a[1].Get());Consume(args,2,true);return true;
    }
    public static bool Image(Wa2EngineMain e,List<Wa2Var> args,bool updateChar)
    {
        int count=updateChar&&OS.GetEnvironment("WA2_TRIAL_COMPONENT")=="special"?12:11;
        var a=Take(args,count);
        if((float)a[9].Get()!=0)throw new NotSupportedException("B2/BC2 rotation is not yet measured in the native runtime");
        int id=a[2].Get()+10*a[1].Get();
        e.RenderImage(id,a[0].Get(),updateChar,0,a[3].Get(),a[4].Get(),a[5].Get(),a[6].Get(),(float)a[7].Get(),(float)a[8].Get());
        bool wait=a[10].Get()!=0;
        foreach(var animator in e.AnimatorMgr._animators)animator.Wait=wait;
        Consume(args,count,!wait);
        if(wait)e.Script.TrialPendingMotion=updateChar?226u:225u;
        return !wait;
    }
    public void ValidateSave()
    {
        if(Enabled&&(Data.Transition||AnyLegacyPan))throw new NotSupportedException($"Saving during an image transition or legacy pan is not yet supported (transition={Data.Transition}, legacy_pan={AnyLegacyPan}); existing save was not opened");
    }
    public void Save(Godot.FileAccess file,Wa2EngineMain e)
        => Save(new SceneSaveWriter(file),e);
    internal void Save(SceneSaveWriter file,Wa2EngineMain e)
    {
        if(!Enabled)return;ValidateSave();
        var envelope=new SaveEnvelope {Motion=Data,PendingScripts=e.ScriptStack.Select(s=>s.TrialPendingMotion).ToArray()};
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(envelope);
        if(bytes.Length>8192)throw new InvalidDataException("Motion save budget");
        file.Store32(0x314d5a54);file.Store32(3);file.Store32((uint)bytes.Length);file.StoreBuffer(bytes);
    }
    public void Load(Godot.FileAccess file,Wa2EngineMain e)
        =>Load(new SceneSaveReader(file),e);
    public void Load(SceneSaveReader file,Wa2EngineMain e)
    {
        if(!Enabled)return;
        ulong position=file.GetPosition();
        if(file.GetLength()-position<4||file.Get32()!=0x314d5a54)
        {file.Seek(position);Seed(0,e.BgInfo.Scale);SeedLegacyPan(e);return;}
        if(file.GetLength()-file.GetPosition()<8)throw new InvalidDataException("Motion save length");
        uint version=file.Get32();if(version!=2&&version!=3)throw new InvalidDataException("Motion save version");
        uint size=file.Get32();if(size>8192||size>file.GetLength()-file.GetPosition())throw new InvalidDataException("Motion save length");
        var envelope=JsonSerializer.Deserialize<SaveEnvelope>(file.GetBuffer(size));
        ValidateEnvelope(envelope,e.ScriptStack.Count);
        Data=envelope.Motion;nextTarget=null;int i=0;foreach(var script in e.ScriptStack)script.TrialPendingMotion=envelope.PendingScripts[i++];
        // V2 predates measured pan; it rejected active legacy pans. The old
        // visible offset remains available, but hidden-slot pan history is not.
        if(version==2)SeedLegacyPan(e);
    }
    internal static void ValidateEnvelope(SaveEnvelope envelope,int frameCount)
    {
        var state=envelope?.Motion;
        if(state==null||state.Selected<0||state.Selected>1||state.Current!=state.Selected||state.Transition||state.Slots?.Length!=2||envelope.PendingScripts?.Length!=frameCount)
            throw new InvalidDataException("Motion save structure");
        foreach(var s in state.Slots)
        {
            if(s==null||s.Elapsed<0)throw new InvalidDataException("Motion save slot");
            foreach(var pair in new[]{s.Initial,s.Target,s.Scale,s.Pivot,s.AppliedPivot})
                if(pair?.Length!=2||pair.Any(v=>!float.IsFinite(v)))throw new InvalidDataException("Motion save vector");
            _=EffectiveDuration(s.Duration);
            var p=s.Pan;
            if(p==null||p.Elapsed<0||p.Initial?.Length!=2||p.Target?.Length!=2||p.Center?.Length!=2||p.Position?.Length!=2||p.Position.Any(v=>!float.IsFinite(v)))
                throw new InvalidDataException("Pan save state");
            _=EffectiveDuration(p.Duration);
        }
        if(envelope.PendingScripts.Any(id=>id!=0&&id!=213&&id!=225&&id!=226))throw new InvalidDataException("Unsupported saved pending command");
    }
    private void SeedLegacyPan(Wa2EngineMain e)
    {
        var texture=TrialColor.Enabled?TrialColor.LoadBackground(e.BgInfo.Path):Wa2Resource.GetTgaImage(e.BgInfo.Path);
        SeedPan(e.BgInfo.Offset,texture.GetSize());
    }
}
