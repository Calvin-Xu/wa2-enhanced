// SPDX-License-Identifier: MIT
// Validate the native presentation format before any live scene mutation.
// Counts are bounded native-format budgets, not inferred original-engine limits.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;

public static class ScenePreflight
{
    private static void Require(bool value,string field)
    {if(!value)throw new InvalidDataException("Scene preflight: "+field);}
    private static int Int(SceneSaveReader r)=>unchecked((int)r.Get32());
    private static int Count(SceneSaveReader r,int maximum,string field)
    {uint n=r.Get32();Require(n<=maximum,field+" count");return (int)n;}
    private static bool Bool(SceneSaveReader r,string field)
    {byte n=r.Get8();Require(n<=1,field+" boolean");return n==1;}
    private static float Float(SceneSaveReader r,string field)
    {float n=r.GetFloat();Require(float.IsFinite(n),field+" finite value");return n;}
    private static string Fixed(SceneSaveReader r,int length,bool unicode=false)
    {
        byte[] b=r.GetBuffer(length);
        string s=unicode?new UnicodeEncoding(false,false,true).GetString(b):new UTF8Encoding(false,true).GetString(b);
        if(!unicode)Require(b.All(v=>v<128),"ASCII field");
        int end=s.IndexOf('\0');
        if(end<0)return s;
        Require(s[end..].All(c=>c=='\0'),"fixed string padding");return s[..end];
    }
    private static string Text(SceneSaveReader r,int max)
        =>new UTF8Encoding(false,true).GetString(r.GetBuffer(Count(r,max,"UTF-8 string")));
    private static void Markup(string text)
    {
        // Use the actual parser on a detached, owned label. Segment -1 parses
        // all pages; neither _Ready nor drawing nor a live glyph cache runs.
        var label=new Wa2Label{Text=text,Segment=-1};
        try{label.Update(-1);}
        catch(Exception error){throw new InvalidDataException("Scene preflight: text markup",error);}
        finally{label.Free();}
    }
    private static void Word(SceneSaveReader r,int expected,string field)
        =>Require(Int(r)==expected,field+" disagrees with interpreter");
    private static void Word(SceneSaveReader r,uint expected,string field)
        =>Require(r.Get32()==expected,field+" disagrees with interpreter");
    private static uint Header(SceneSaveReader r,uint magic,params uint[] versions)
    {Require(r.Get32()==magic,"extension signature");uint version=r.Get32();Require(versions.Contains(version),"extension version");return version;}
    private static void Locals(SceneSaveReader r,CoreSnapshot.Frame frame)
    {
        foreach(int v in frame.Integers)Word(r,v,"scalar integer");
        foreach(int v in frame.FloatBits)Word(r,v,"scalar float bits");
        int controls=Count(r,15,"control");Require(controls==frame.Controls.Length,"control extent");
        foreach(var control in frame.Controls)
        {
            Word(r,control.Type,"control type");Word(r,control.Count,"control count");
            Word(r,control.Pos,"control cursor");Word(r,control.Flag,"control flag");
            foreach(var n in control.PosArr)Word(r,n,"control position");
            foreach(var n in control.FlagArr)Word(r,n,"control flags");
        }
        int operands=Count(r,256,"operand");Require(operands==frame.Operands.Length,"operand extent");
        foreach(var v in frame.Operands)
        {Word(r,v.Kind,"operand kind");Word(r,v.Type,"operand type");Word(r,v.Reserved,"operand reserved");Word(r,v.Integer,"operand integer");Word(r,v.FloatBits,"operand float bits");}
    }
    private sealed class Resources
    {
        private readonly HashSet<string> checkedPaths=new(StringComparer.OrdinalIgnoreCase);
        private long bytes;
#if DEBUG
        private int tracedResources;
#endif
        [System.Diagnostics.Conditional("DEBUG")]
        private void MarkResource(string label, bool begin)
        {
#if DEBUG
            if (begin) tracedResources++;
            if (tracedResources <= 100) EnhancedFlowTrace.Mark(label);
#endif
        }
        private static string Name(string name)
        {
            Require(!string.IsNullOrEmpty(name)&&name.Length<=256&&!name.Contains('/')&&!name.Contains('\\')&&
                !name.Contains('\0')&&!name.Contains(':')&&name!="."&&name!="..","resource name");
            return name.ToLowerInvariant();
        }
        public bool Exists(string path)=>Wa2Resource.FileDic.ContainsKey(Name(path));
        private byte[] Read(string path)
        {
            var data=Wa2Resource.LoadFileBuffer(Name(path));Require(data!=null,"missing resource "+path);
            bytes+=data.Length;Require(bytes<=256L*1024*1024,"decoded resource budget");return data;
        }
        public void Image(string path)
        {
            path=Name(path);if(!checkedPaths.Add(path))return;
            MarkResource("save.preflight.image.begin", true);
            byte[] data=Read(path);using var image=new Godot.Image();
            Error result;
            if(path.EndsWith(".tga")){
                Require(data.Length>=18,"TGA header");
                int w=BitConverter.ToUInt16(data,12),h=BitConverter.ToUInt16(data,14);
                Require(w>0&&h>0&&(long)w*h<=32*1024*1024,"TGA dimensions");
                // Use the same measured palette/alpha-capable decoder as
                // direct resources. Godot's generic TGA loader rejects the
                // original indexed steam atlas despite valid resource data.
                using var decoded=TrialAssets.DecodeTga(data);
                Require(decoded!=null&&!decoded.IsEmpty(),"image decode "+path);
                MarkResource("save.preflight.image.end", false);return;
            }else{
                Require(path.EndsWith(".bmp")&&data.Length>=26&&data[0]=='B'&&data[1]=='M',"BMP header");
                result=image.LoadBmpFromBuffer(data);
            }
            Require(result==Error.Ok&&!image.IsEmpty(),"image decode "+path);
            MarkResource("save.preflight.image.end", false);
        }
        public void Curve(string path)
        {
            if(path=="")return;path=Name(path);if(!checkedPaths.Add(path))return;
            Require(Read(path).Length is 256 or 768 or 1280,"color curve length");
        }
        public void Sound(string path)
        {
            path=Name(path);if(!checkedPaths.Add(path))return;
            MarkResource("save.preflight.audio.begin", true);
            byte[] data=Read(path);
            using AudioStream audio=path.EndsWith(".wav")?AudioStreamWav.LoadFromBuffer(data):AudioStreamOggVorbis.LoadFromBuffer(data);
            Require(audio!=null&&double.IsFinite(audio.GetLength())&&audio.GetLength()>0,"audio decode "+path);
            MarkResource("save.preflight.audio.end", false);
        }
        public void Voice(int label,int id,int chr)
        {Require(label>=0&&id>=0&&chr>=0,"backlog voice identity");Require(Exists($"{label:D4}_{id:D4}_{chr:D2}.ogg"),"missing backlog voice");}
        public void Se(int id)
        {Require(id>=0,"SE id");string wav=$"se_{id:D4}.wav";Sound(Exists(wav)?wav:$"se_{id:D4}.ogg");}
        public void Bgm(int id)
        {
            if(id<0)return;
            string one=$"bgm_{id:D3}.ogg";
            if(Exists(one))Sound(one);else{Sound($"bgm_{id:D3}_a.ogg");Sound($"bgm_{id:D3}_b.ogg");}
        }
        public void Animation(string path)
        {
            var animation=BmpAnimationData.Parse(Read(path));Image(animation.TexturePath);
            var atlas=Read(animation.TexturePath);
            int width=BitConverter.ToUInt16(atlas,12),height=BitConverter.ToUInt16(atlas,14);
            foreach(var rect in animation.Rectangles)
                Require(rect.End.X<=width&&rect.End.Y<=height,"animation atlas rectangle bounds");
        }
    }
    private static void JsonShape(JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.Object){
            var names=new HashSet<string>();foreach(var p in value.EnumerateObject())
            {Require(names.Add(p.Name),"duplicate extension JSON property");JsonShape(p.Value);}
        }else if(value.ValueKind==JsonValueKind.Array)foreach(var v in value.EnumerateArray())JsonShape(v);
    }
    private static void Fields(JsonElement element,params string[] names)
    {Require(element.ValueKind==JsonValueKind.Object&&names.All(n=>element.TryGetProperty(n,out _)),"missing extension JSON field");}
    public static void Validate(SceneSaveReader r,CoreSnapshot.Validated core,Wa2EngineMain engine)
    {
        EnhancedFlowTrace.Mark("save.preflight.begin");
        Require(core!=null&&!core.Applied&&core.Engine==engine,"snapshot owner");
        var state=core.State;var resources=new Resources();
        r.Seek(0);
        Require(SceneSaveReader.TryPreviewDate(r.GetBuffer(SceneSaveReader.TimestampBytes), out _), "timestamp");
        r.Seek(0x1b020);_=SceneScriptIdentity.Restore(r.GetBuffer(8),state.Frames[0].Name);
        r.GetBuffer(16); // Story calendar values are preserved, not interpreted as a system date.
        string dialogue=Fixed(r,1024,true),name=Fixed(r,16,true);
        var encoded=state.TextSources;
        Require(state.Version<5 || encoded!=null,"missing player text provenance");
        if(encoded!=null)
        {SceneTextProvenance.MatchFixed(encoded.Dialogue,dialogue,512);SceneTextProvenance.MatchFixed(encoded.Name,name,8);dialogue=encoded.Dialogue.Text;}
        else {Markup(dialogue);Markup(name);}
        Word(r,state.Frames[0].Cursor,"active cursor");foreach(int v in state.Globals)Word(r,v,"global");
        Locals(r,state.Frames[0]);
        int chars=Count(r,engine.Chars.Length,"character");var positions=new HashSet<int>();
        for(int i=0;i<chars;i++){
            int pos=Int(r),id=Int(r),number=Int(r);
            Require(pos>=0&&pos<engine.Chars.Length&&positions.Add(pos)&&Wa2Def.CharDict.ContainsKey(id)&&number>=0,"character identity/position");
            resources.Image($"{Wa2Def.CharDict[id]}{number:D6}.tga");
        }
        int choices=Count(r,Math.Min(3,engine.AdvMain.SelectMessageContainer.GetChildCount()),"choice");
        Require(encoded==null || encoded.Choices.Length==choices,"choice text extent");
        Require((choices>0)==(state.Frames[0].Command?.Function==209),"choice invocation relationship");
        bool ValidFlag(int flag)=>flag>=0&&0x268480L+4L*flag+4<=(long)engine.SysSav.GetLength();
        if(choices>0)Require(ValidFlag(state.SelectIndex),"choice read-state flag");
        for(int i=0;i<choices;i++){string text=Fixed(r,64,true);if(encoded!=null)SceneTextProvenance.MatchFixed(encoded.Choices[i],text,32);else Markup(text);Require(ValidFlag(Int(r)),"choice flag");r.GetBuffer(8);}
        int time=Int(r);Require(time is >=0 and <=3,"character time mode");_=Int(r);Word(r,0,"reserved field");
        string background=Fixed(r,32,true);if(background!="")resources.Image(background);
        for(int i=0;i<4;i++)_=Float(r,"background transform");r.GetBuffer(24);
        int bgm=Int(r),loop=Int(r),volume=Int(r);Require(loop is 0 or 1&&volume is >=0 and <=256,"BGM policy");resources.Bgm(bgm);
        Word(r,state.Message,"message index");string effect=Fixed(r,16);resources.Curve(effect);
        int segment=Int(r);Require(segment>=0&&segment<=dialogue.Length+1,"dialogue segment");
        Require(Int(r) is >=0 and <=2,"dialogue parse mode");_=Bool(r,"wait-key");
        int seCount=Count(r,engine.SoundMgr.SeAudios.Length,"looping SE");var channels=new HashSet<int>();
        for(int i=0;i<seCount;i++){
            int channel=Int(r),id=Int(r),gain=Int(r);bool looping=Bool(r,"SE loop");
            Require(channel>=0&&channel<engine.SoundMgr.SeAudios.Length&&channels.Add(channel),"SE channel");
            Require(looping&&gain is >=0 and <=256,"SE loop/gain");resources.Se(id);
            int bus=AudioServer.GetBusIndex(engine.SoundMgr.SeAudios[channel].Bus);
            Require(bus>=1&&AudioServer.GetBusSend(bus).ToString()=="Master","SE bus route");
        }
        _=Bool(r,"novel");int callers=Count(r,15,"caller");Require(callers==state.Frames.Length-1,"caller extent");
        for(int i=1;i<=callers;i++){
            _=SceneScriptIdentity.Restore(r.GetBuffer(8),state.Frames[i].Name);Word(r,state.Frames[i].Cursor,"caller cursor");Locals(r,state.Frames[i]);
        }
        _=Bool(r,"ero");int bitmaps=Count(r,4096,"bitmap");var keys=new HashSet<int>();
        for(int i=0;i<bitmaps;i++){
            Require(keys.Add(Int(r)),"duplicate bitmap key");string path=Fixed(r,32,true);int type=Int(r);
            Require(type is 0 or 1,"bitmap type");if(type==0)resources.Image(path);else resources.Animation(path);
            for(int k=0;k<5;k++)_=Float(r,"bitmap transform");_=Int(r);
            Require(Int(r) is >=-4096 and <=4096,"bitmap layer");float alpha=Float(r,"bitmap alpha");Require(alpha>=0&&alpha<=1,"bitmap alpha bounds");
        }
        int weather=Count(r,1,"weather presence");
        if(weather==1){int flag=Int(r);r.GetBuffer(12);int count=Int(r);r.GetBuffer(8);
            Require(count is >0 and <=65536,"weather particle budget");
            if((byte)flag==1){resources.Image("sakura1_2.tga");resources.Image("sakura2.tga");resources.Image("sakura3.tga");}
            else if((byte)flag is 3 or 4 or 6)resources.Image("weather.tga");}
        Header(r,0x4c423257,1);int backlogs=Count(r,256,"backlog");
        Require(encoded==null || encoded.Backlogs.Length==backlogs,"history text extent");
        for(int i=0;i<backlogs;i++){
            string historyName=Text(r,65536),text=Text(r,65536);
            if(encoded!=null){SceneTextProvenance.Match(encoded.Backlogs[i].Name,historyName);SceneTextProvenance.Match(encoded.Backlogs[i].Text,text);}
            else {Markup(historyName);Markup(text);}
            int page=Int(r);Require(page>=0&&page<=text.Length+1,"backlog segment");
            int voices=Count(r,64,"backlog voice");for(int k=0;k<voices;k++){
                int chr=Int(r),id=Int(r),label=Int(r),gain=Int(r);Require(gain is >=0 and <=256,"backlog gain");resources.Voice(label,id,chr);}
        }
        Header(r,0x314c4354,1);_=Count(r,256,"background chroma");_=Count(r,256,"character chroma");
        string bgEffect=Text(r,256),chrEffect=Text(r,256),bgCurve=Text(r,256);
        resources.Curve(bgEffect);resources.Curve(chrEffect);
        if(bgCurve!=""&&resources.Exists(bgCurve))resources.Curve(bgCurve);
        else if(chars>0&&time>0)resources.Curve(new[]{"","evening.amp","night.amp","indoor.amp"}[time]);
        uint motionVersion=Header(r,0x314d5a54,2,3);byte[] motion=r.GetBuffer(Count(r,8192,"motion payload"));
        using(var doc=JsonDocument.Parse(motion)){
            JsonShape(doc.RootElement);Fields(doc.RootElement,"Motion","PendingScripts");
            var m=doc.RootElement.GetProperty("Motion");Fields(m,"Selected","Current","Slots","PauseFlag","PauseThreshold","PauseCounter","Transition");
            foreach(var slot in m.GetProperty("Slots").EnumerateArray()){
                Fields(slot,"Active","Initial","Target","Scale","Pivot","AppliedPivot","Elapsed","Duration","Curve");
                if(motionVersion==3){Fields(slot,"Pan");Fields(slot.GetProperty("Pan"),"Active","Initial","Target","Center","Position","Elapsed","Duration","Curve");}
            }
        }
        var envelope=JsonSerializer.Deserialize<TrialMotion.SaveEnvelope>(motion);TrialMotion.ValidateEnvelope(envelope,state.Frames.Length);
        Require(envelope.PendingScripts.SequenceEqual(state.Frames.Select(f=>f.Motion)),"pending motion disagrees with interpreter");
        Header(r,0x31494c54,1);byte[] locals=r.GetBuffer(Count(r,262144,"indexed-local payload"));
        using(var doc=JsonDocument.Parse(locals)){
            JsonShape(doc.RootElement);Require(doc.RootElement.ValueKind==JsonValueKind.Array,"indexed-local JSON shape");
            foreach(var f in doc.RootElement.EnumerateArray()){Fields(f,"Name","Cursor","Locals");Fields(f.GetProperty("Locals"),"IntTail","FloatTailBits");}
        }
        var frames=JsonSerializer.Deserialize<TrialLocals.SavedFrame[]>(locals);Require(frames?.Length==state.Frames.Length,"indexed-local frames");
        for(int i=0;i<frames.Length;i++){
            var f=frames[i];var expected=state.Frames[i];
            Require(f!=null&&f.Name==expected.Name&&f.Cursor==expected.Cursor&&f.Locals?.IntTail?.Length==390&&f.Locals.FloatTailBits?.Length==390,"indexed-local identity");
            Require(f.Locals.IntTail.SequenceEqual(expected.Indexed.IntTail)&&f.Locals.FloatTailBits.SequenceEqual(expected.Indexed.FloatTailBits),"indexed locals disagree with interpreter");
        }
        SceneBitmapGeometry.Read(r,keys);
        SceneScreenColor.Read(r);
        Require(r.GetPosition()==r.GetLength(),"unrecognized presentation tail");
        r.Seek(0);
        EnhancedFlowTrace.Mark("save.preflight.end");
    }
}
