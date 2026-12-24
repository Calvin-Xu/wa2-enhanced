// Independently authored case-driven engine-API replay. No OS/input synthesis.
// Matches observed command entries; original polling/timing are different layers.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;

public partial class TrialReplay : Node
{
    private static TrialReplay active;
    private JsonDocument document;
    private JsonElement spec,commands;
    private string folder,entry,lastWait;
    private Dictionary<uint,int> argumentCounts=new();
    private Dictionary<int,JsonElement> queryResults=new();
    private Dictionary<int,JsonElement> choiceCases=new();
    private HashSet<int> choiceSaved=new(),choiceObserved=new(),choiceSelected=new();
    private int commandIndex,messageIndex,advances,captures;
    private bool entered,done,saveDone;
    private bool endpointCompletionRequested;
    private int exactCheckpoint=-1,exactCheckpointLine;
    private string exactCheckpointScript;
    private string restartMode;
    private double elapsed,settled,pendingSeconds;
    private string pendingCapture;
    private string pendingIdentity;
    private bool pendingChoice;
    private void Log(object row)=>System.IO.File.AppendAllText(Path.Combine(folder,"replay.jsonl"),JsonSerializer.Serialize(row)+"\n");
    private static string Hash(string s)=>TrialSpeaker.TextHash(s);
    private static string Identity(Wa2EngineMain e)=>$"{e.Script?.ScriptName}:{e.CurMessageIdx}:{e.Script?.ScriptPos}:{e.AdvMain.TextLabel.Segment}:{e.AdvMain.WaitKey}:{Hash(e.AdvMain.TextLabel.Text)}:{Hash(e.AdvMain.NameLabel.Text)}";
    private static object[][] ChoiceItems(Wa2EngineMain e)=>e.SelectItems.Select(i=>new object[]{
        new{kind="string",utf8_sha256=Hash(i.Text),utf8_bytes=System.Text.Encoding.UTF8.GetByteCount(i.Text)},
        new{kind="int",value=i.V1},new{kind="int",value=i.V2},new{kind="int",value=i.V3}}).ToArray();
    private static string ChoiceIdentity(Wa2EngineMain e)=>JsonSerializer.Serialize(new{
        visible=e.AdvMain.SelectMessageContainer.Visible,index=e.SelectIdx,items=ChoiceItems(e),
        script=TrialSave.ScriptState(e.Script),stack=e.ScriptStack.Select(TrialSave.ScriptState).ToArray(),
        flags_sha256=Hash(JsonSerializer.Serialize(e.GameFlags))});
    public override void _Ready()
    {
        // A window manager or display change can resize the research window.
        // Keep the replay's logical render target fixed instead of resampling
        // its screenshots. This fixture setting is not a window/input claim.
        GetWindow().ContentScaleSize=new Vector2I(1280,720);
        GetWindow().ContentScaleMode=Window.ContentScaleModeEnum.Viewport;
        GetWindow().ContentScaleAspect=Window.ContentScaleAspectEnum.Keep;
        active=this;folder=Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"),OS.GetEnvironment("WA2_TRIAL_RUN"));
        restartMode=OS.GetEnvironment("WA2_TRIAL_RESTART_MODE");
        if(restartMode!=""&&restartMode!="writer"&&restartMode!="reader")throw new InvalidDataException("Unknown restart mode");
        document=JsonDocument.Parse(System.IO.File.ReadAllText(OS.GetEnvironment("WA2_TRIAL_REPLAY_CASE")));
        spec=document.RootElement;commands=spec.GetProperty("commands");entry=spec.GetProperty("entry_script").GetString();
        if(spec.GetProperty("component").GetString()!=OS.GetEnvironment("WA2_TRIAL_COMPONENT"))throw new InvalidDataException("Replay component mismatch");
        if(commands.GetArrayLength()<1||commands.GetArrayLength()>10000)throw new InvalidDataException("Replay case command bound");
        if(spec.TryGetProperty("core_v1_extension",out var extension)){
            var selection=extension.GetProperty("selection");
            exactCheckpoint=selection.GetProperty("checkpoint_command_index").GetInt32();
            var identity=selection.GetProperty("checkpoint");
            if(identity.GetArrayLength()!=2||exactCheckpoint<0||exactCheckpoint>=commands.GetArrayLength())
                throw new InvalidDataException("Frozen checkpoint shape");
            exactCheckpointScript=identity[0].GetString();exactCheckpointLine=identity[1].GetInt32();
            var command=commands[exactCheckpoint];uint id=command.GetProperty("function").GetUInt32();
            if(id is not (130 or 131)||command.GetProperty("script").GetString()!=exactCheckpointScript||
               command.GetProperty("arguments")[1].GetProperty("value").GetInt32()!=exactCheckpointLine)
                throw new InvalidDataException("Frozen checkpoint differs from command identity");
        }
        foreach(var command in commands.EnumerateArray()){
            uint id=command.GetProperty("function").GetUInt32();int count=command.GetProperty("arguments").GetArrayLength();
            if(argumentCounts.TryGetValue(id,out int previous)&&previous!=count)throw new InvalidDataException("Inconsistent original argument count");
            argumentCounts[id]=count;
        }
        if(spec.TryGetProperty("query_replay",out var replayQueries)&&replayQueries.GetBoolean()){
            foreach(var result in spec.GetProperty("query_results").EnumerateArray()){
                uint id=result.GetProperty("function").GetUInt32();
                if(id!=8&&id!=18&&id!=204&&id!=205)throw new InvalidDataException("Unapproved environment-query ID");
                queryResults.Add(result.GetProperty("index").GetInt32(),result);
            }
        }
        if(spec.TryGetProperty("choices",out var choices))foreach(var choice in choices.EnumerateArray()){
            int index=choice.GetProperty("command_index").GetInt32(),selected=choice.GetProperty("selected_index").GetInt32();
            if(index<0||index>=commands.GetArrayLength()||commands[index].GetProperty("function").GetUInt32()!=209||
               selected<0||selected>=choice.GetProperty("items").GetArrayLength())throw new InvalidDataException("Invalid case choice");
            choiceCases.Add(index,choice);
        }
        RenderingServer.FramePostDraw+=Drawn;
        Log(new{kind="start",name=spec.GetProperty("name").GetString(),commands=commands.GetArrayLength(),
            process_id=System.Diagnostics.Process.GetCurrentProcess().Id,
            argument_projection=TrialMotion.Enabled?"fnc_choice_motion_tail_v5":"fnc_211_225_int_to_float_v2",
            render_target="fixed_1280x720_viewport",
            scope="Native StartScript/OpenGame and ClickAdv engine API calls; no ordinary menu/input or timing equivalence"});
    }
    public override void _ExitTree(){RenderingServer.FramePostDraw-=Drawn;active=null;document?.Dispose();}
    public static object[] Project(uint id,object[] operands)
    {
        if(active==null||!active.entered||!active.argumentCounts.TryGetValue(id,out int count))return operands;
        if(operands.Length<count){active.Fail("Native operands shorter than declaration",new{id,required=count,observed=operands.Length});throw new InvalidDataException("Native operands shorter than declaration");}
        // Measured motion and choice handlers consume the last declared operands. Other
        // legacy handlers still index the first arguments; retain that known
        // limitation and all raw operands in the passive trace.
        object[] projected=TrialMotion.Enabled && (id==209||id==210||id==211||id==213||id==214||id==225||id==226)
            ? operands.TakeLast(count).ToArray() : operands.Take(count).ToArray();
        // Measured original FNC 211 slots 0..1 and 225 slots 7..9
        // marshal int32 to float32 at their handler boundaries.
        // This comparison projection does not alter the native operand stack.
        if(id==211||id==225||id==226){
            int first=id==211?0:7,last=id==211?1:9;
            for(int i=first;i<=last;i++){
                var raw=JsonSerializer.SerializeToElement(projected[i]);
                if(raw.GetProperty("kind").GetString()!="int")continue;
                int value=raw.GetProperty("value").GetInt32();
                projected[i]=new{kind="float",bits=unchecked((uint)BitConverter.SingleToInt32Bits((float)value))};
                active.Log(new{kind="argument_projection",function=id,index=active.commandIndex,argument=i,
                    original_operand=raw,marshaled_projection=projected[i],scope="Comparison-only declared float conversion; no native operand mutation"});
            }
        }
        return projected;
    }
    public static void Command(Wa2Script script,uint id,object[] arguments)
    {
        var self=active;if(self==null||!self.entered||self.done)return;
        var observed=new{script=script.ScriptName,offset=script.ScriptPos-8,function=id,arguments};
        string actual=JsonSerializer.Serialize(observed);
        if(self.commandIndex>=self.commands.GetArrayLength()){
            self.Fail("Unexpected command after selected endpoint",new{index=self.commandIndex,observed});throw new InvalidDataException("Unexpected command after selected endpoint");
        }
        var expected=self.commands[self.commandIndex];
        var wanted=new{script=expected.GetProperty("script").GetString(),offset=expected.GetProperty("offset").GetUInt32(),
            function=expected.GetProperty("function").GetUInt32(),arguments=expected.GetProperty("arguments")};
        if(actual!=JsonSerializer.Serialize(wanted)){
            self.Fail("First command divergence",new{index=self.commandIndex,expected=wanted,observed});
            throw new InvalidDataException("Replay first command divergence at index "+self.commandIndex);
        }
        self.Log(new{kind="command_match",index=self.commandIndex,script=script.ScriptName,offset=script.ScriptPos-8,function=id});self.commandIndex++;
    }
    public static void Return(Wa2Script script,uint id)
    {
        var self=active;if(self==null||self.done||!self.entered)return;
        int index=self.commandIndex-1;
        if(self.queryResults.TryGetValue(index,out var query)){
            if(query.GetProperty("function").GetUInt32()!=id||script.Command?.Result==null)throw new InvalidDataException("Recorded query return boundary mismatch");
            var result=script.Command.Result;
            if(result.CmdType!=CmdType.VAR||result.ValType!=ValueType.INT)throw new InvalidDataException("Unexpected native query return representation");
            int observed=result.IntValue,supplied=query.GetProperty("value").GetInt32();
            result.IntValue=supplied;
            self.Log(new{kind="environment_query_replay",index,function=id,native_value=observed,supplied_value=supplied,
                scope="Explicit original recorded return substitution; actual native clock/input semantics not verified"});
        }
        if(self.endpointCompletionRequested&&index==self.commands.GetArrayLength()-1)
            self.Complete(Wa2EngineMain.Engine,"completed_command");
    }
    private void Drawn()
    {
        if(pendingCapture==null||done)return;
        var e=Wa2EngineMain.Engine;
        if(e==null||(pendingChoice?ChoiceIdentity(e):Identity(e))!=pendingIdentity){Fail("State changed before selected frame",new{pendingIdentity});return;}
        // The engine SubViewport intentionally excludes UI and is also used for
        // save thumbnails. The replay artifact must include the composed frame.
        using var image=GetViewport().GetTexture().GetImage();
        if(image.GetWidth()!=1280||image.GetHeight()!=720){Fail("Unexpected replay capture geometry",new{
            width=image.GetWidth(),height=image.GetHeight(),window_size=GetWindow().Size.ToString(),
            content_scale_mode=GetWindow().ContentScaleMode.ToString()});return;}
        image.SavePng(Path.Combine(folder,pendingCapture));
        Log(new{kind="capture",file=pendingCapture,identity=pendingIdentity,index=messageIndex-1,command_index=commandIndex,
            phase=pendingChoice?"choice":"dialogue",viewport="root_composite",dialogue_visible=e.AdvMain.IsVisibleInTree()});
        captures++;pendingCapture=null;pendingChoice=false;
    }
    private void Choice(Wa2EngineMain e,double delta)
    {
        int index=commandIndex-1;
        if(!choiceCases.TryGetValue(index,out var choice)||choiceSelected.Contains(index)){
            Fail("Unplanned choice requires an explicit case branch",new{index});return;
        }
        string actual=JsonSerializer.Serialize(ChoiceItems(e));
        if(actual!=JsonSerializer.Serialize(choice.GetProperty("items"))||e.Script.ScriptName!=choice.GetProperty("script").GetString()||
           e.Script.ScriptPos!=choice.GetProperty("offset").GetUInt32()+8){
            Fail("Choice items or boundary differ",new{index,observed=ChoiceItems(e)});return;
        }
        if(e.AnimatorMgr.WaitAnimation()||e.WaitTimer.IsActive()){settled=0;return;}
        if(choiceObserved.Add(index)){
            Log(new{kind="choice_wait",index,script=e.Script.ScriptName,cursor=e.Script.ScriptPos,selection_flag_index=e.SelectIdx,
                items=ChoiceItems(e),state=ChoiceIdentity(e),seconds=elapsed});
            pendingChoice=true;pendingIdentity=ChoiceIdentity(e);pendingCapture=$"choice-{index:D4}.png";pendingSeconds=0;settled=0;return;
        }
        if(pendingCapture!=null)return;
        settled+=delta;if(settled<spec.GetProperty("settle_seconds").GetDouble())return;
        if(spec.TryGetProperty("save_before_choices",out var saving)&&saving.GetBoolean()&&choiceSaved.Add(index)){
            string before=ChoiceIdentity(e);e.GameSav.SaveData(1);e.GameSav.LoadData(1);string after=ChoiceIdentity(e);
            Log(new{kind="choice_save_roundtrip",index,before,after,equal=before==after});
            if(before!=after){Fail("Save/load changed choice, variables or control state",new{index});return;}
            settled=0;return;
        }
        int selected=choice.GetProperty("selected_index").GetInt32();
        var item=e.SelectItems[selected];
        if(e.ReadSysFlag(item.V1)!=item.V2){Fail("Case selected a disabled native choice",new{index,selected});return;}
        var script=e.Script;uint cursor=script.ScriptPos;int flagIndex=e.SelectIdx,beforeFlag=e.ReadSysFlag(flagIndex);
        e.AdvMain.OnSelectMessageButtonDown(selected);
        Log(new{kind="choice_selected",index,selected_index=selected,cursor_before=cursor,cursor_after=script.ScriptPos,
            visible=e.AdvMain.SelectMessageContainer.Visible,remaining_items=e.SelectItems.Count,
            result=script.Command?.Result?.IntValue,flag_index=flagIndex,flag_before=beforeFlag,flag_after=e.ReadSysFlag(flagIndex),
            scope="Existing native choice-button handler; no result/PC substitution; original input and flag parity are separate"});
        choiceSelected.Add(index);settled=0;lastWait=null;
    }
    public override void _Process(double delta)
    {
        if(done)return;elapsed+=delta;
        try{
            if(elapsed>spec.GetProperty("deadline_seconds").GetDouble()){Fail("Replay deadline",new{});return;}
            // Static windows may stop delivering FramePostDraw. Request a
            // bounded diagnostic draw; this is explicit in the evidence and
            // does not count as an ordinary render-cadence observation.
            if(pendingCapture!=null){
                pendingSeconds+=delta;
                if(pendingSeconds>=0.5){
                    pendingSeconds=0;
                    Log(new{kind="requested_capture_draw",file=pendingCapture,seconds=elapsed});
                    RenderingServer.ForceDraw(false,0);
                }
            }
            var e=Wa2EngineMain.Engine;if(e?.VideoPlayer==null)return;
            if(!entered){
                if(e.State!=Wa2EngineMain.GameState.TITLE||e.VideoPlayer.IsPlaying)return;
                if(restartMode=="reader"){Resume(e);return;}
                entered=true;Log(new{kind="entry",script=entry,seconds=elapsed});TrialTrace.Entry(entry);e.StartScript(entry);e.UiMgr.OpenGame();return;
            }
            if(!saveDone&&exactCheckpoint>=0&&commandIndex>exactCheckpoint+1){
                Fail("Missed frozen checkpoint",new{expected_command=exactCheckpoint+1,commandIndex});return;
            }
            if(e.AdvMain.SelectMessageContainer.Visible){Choice(e,delta);return;}
            bool ready=e.State==Wa2EngineMain.GameState.GAME&&e.Script!=null&&e.AdvMain.State==Wa2AdvMain.AdvState.WAIT_CLICK&&
                !e.VideoPlayer.IsPlaying&&!e.AnimatorMgr.WaitAnimation()&&!e.WaitTimer.IsActive();
            if(!ready){settled=0;return;}
            string identity=Identity(e);
            if(identity!=lastWait){
                lastWait=identity;settled=0;
                Log(new{kind="settled_message",index=messageIndex,script=e.Script.ScriptName,line=e.CurMessageIdx,cursor=e.Script.ScriptPos,
                    segment=e.AdvMain.TextLabel.Segment,wait_key=e.AdvMain.WaitKey,text_sha256_utf8=Hash(e.AdvMain.TextLabel.Text),
                    name_sha256_utf8=Hash(e.AdvMain.NameLabel.Text),command_index=commandIndex,stack_depth=e.ScriptStack.Count,
                    seconds=elapsed});
                bool endpoint=commandIndex==commands.GetArrayLength();
                if(messageIndex%spec.GetProperty("capture_every").GetInt32()==0||endpoint){
                    pendingIdentity=identity;pendingCapture=$"replay-{messageIndex:D4}-{e.Script.ScriptName}-{e.CurMessageIdx}.png";pendingSeconds=0;
                }
                messageIndex++;return;
            }
            settled+=delta;
            if(settled<spec.GetProperty("settle_seconds").GetDouble()||pendingCapture!=null)return;
            // Script messages need not each create a settled UI stop. Select
            // extension checkpoints by the frozen command/site, never by a
            // count of displayed stops (4000 has a skipped stop before line48).
            bool checkpoint=exactCheckpoint>=0
                ? commandIndex==exactCheckpoint+1&&e.Script.ScriptName==exactCheckpointScript&&
                    e.CurMessageIdx==exactCheckpointLine&&e.Script.ScriptPos==commands[exactCheckpoint].GetProperty("offset").GetUInt32()+8
                : messageIndex-1==spec.GetProperty("save_checkpoint_index").GetInt32();
            if(!saveDone&&checkpoint){
                Log(new{kind="save_checkpoint_selected",command_index=commandIndex,script=e.Script.ScriptName,
                    line=e.CurMessageIdx,cursor=e.Script.ScriptPos,exact_frozen_site=exactCheckpoint>=0});
                saveDone=true;string before=Identity(e);e.GameSav.SaveData(0);
                if(restartMode=="writer"){WriteRestart(e);return;}
                e.GameSav.LoadData(0);
                string after=Identity(e);Log(new{kind="save_roundtrip",before,after,equal=before==after,index=messageIndex-1});
                if(before!=after){Fail("Save/load changed dialogue identity",new{});return;}
                settled=0;return;
            }
            if(commandIndex==commands.GetArrayLength()){
                var endpoint=spec.GetProperty("endpoint");
                if(e.Script.ScriptName!=endpoint.GetProperty("script").GetString()||e.CurMessageIdx!=endpoint.GetProperty("line").GetInt32()){
                    Fail("Final command reached wrong displayed state",new{identity});return;
                }
                if(choiceSelected.Count!=choiceCases.Count){Fail("Recorded choices were not all selected",new{});return;}
                if(spec.TryGetProperty("endpoint_completed_in_reference_snapshot",out var closed)&&closed.GetBoolean()&&e.Script.Command!=null){
                    if(!endpointCompletionRequested){endpointCompletionRequested=true;e.InputHost.QueueAdvance();e.ClickAdv(false);}
                    return;
                }
                Complete(e,"settled_dialogue");return;
            }
            if(++advances>1000){Fail("Replay advance budget",new{});return;}
            Log(new{kind="engine_advance",index=advances,identity,seconds=elapsed,ticks_usec=Time.GetTicksUsec()});
            e.InputHost.QueueAdvance();e.ClickAdv(false);settled=0;
        }catch(Exception ex){if(!done)Fail("Replay exception",new{error=ex.ToString()});}
    }
    private void Complete(Wa2EngineMain e,string boundary){
        done=true;Log(new{kind="complete",command_matches=commandIndex,messages=messageIndex,advances,captures,saveDone,
            choices=choiceSelected.Count,choice_saves=choiceSaved.Count,seconds=elapsed,identity=Identity(e),boundary});
        TrialQuit.Request(this,"replay_complete");
    }
    // This envelope contains replay-observer position only. All interpreter and
    // host continuation state is restored by the production GameSav entry point.
    private void WriteRestart(Wa2EngineMain e){
        byte[] core=CoreSnapshot.Encode(e);
        var context=new{schema=1,case_sha256=TrialSpeaker.TextHash(document.RootElement.GetRawText()),
            writer_process_id=System.Diagnostics.Process.GetCurrentProcess().Id,
            commandIndex,messageIndex,advances,captures,lastWait,choiceSaved=choiceSaved.ToArray(),
            choiceObserved=choiceObserved.ToArray(),choiceSelected=choiceSelected.ToArray(),
            core_base64=Convert.ToBase64String(core),identity=Identity(e)};
        System.IO.File.WriteAllText(Path.Combine(folder,"restart-context.json"),JsonSerializer.Serialize(context));
        Log(new{kind="restart_writer_saved",command_index=commandIndex,messages=messageIndex,identity=Identity(e),core_bytes=core.Length});
        done=true;TrialQuit.Request(this,"replay_restart_writer");
    }
    private void Resume(Wa2EngineMain e){
        using var saved=JsonDocument.Parse(System.IO.File.ReadAllText(OS.GetEnvironment("WA2_TRIAL_RESTART_CONTEXT")));
        var state=saved.RootElement;
        if(state.GetProperty("schema").GetInt32()!=1||state.GetProperty("case_sha256").GetString()!=TrialSpeaker.TextHash(spec.GetRawText()))
            throw new InvalidDataException("Restart observer case identity mismatch");
        if(state.GetProperty("writer_process_id").GetInt32()==System.Diagnostics.Process.GetCurrentProcess().Id)
            throw new InvalidDataException("Restart requires distinct processes");
        commandIndex=state.GetProperty("commandIndex").GetInt32();messageIndex=state.GetProperty("messageIndex").GetInt32();
        advances=state.GetProperty("advances").GetInt32();captures=state.GetProperty("captures").GetInt32();
        lastWait=state.GetProperty("lastWait").GetString();
        choiceSaved=state.GetProperty("choiceSaved").EnumerateArray().Select(x=>x.GetInt32()).ToHashSet();
        choiceObserved=state.GetProperty("choiceObserved").EnumerateArray().Select(x=>x.GetInt32()).ToHashSet();
        choiceSelected=state.GetProperty("choiceSelected").EnumerateArray().Select(x=>x.GetInt32()).ToHashSet();
        // Exercise the production rejection path before the valid restore. The
        // writer's saved bytes remain immutable in its exited private session.
        // This reader owns an independent copy, including its rejected variant.
        e.StartScript(entry);
        byte[] beforeRejection=CoreSnapshot.Encode(e);
        string slot=e.SavPath+"sav00.sav";
        byte[] validSlot=System.IO.File.ReadAllBytes(slot),invalidSlot=(byte[])validSlot.Clone();
        invalidSlot[^1]^=0x80;
        System.IO.File.WriteAllBytes(Path.Combine(folder,"restart-rejected.sav"),invalidSlot);
        System.IO.File.WriteAllBytes(slot,invalidSlot);
        bool rejected=false;
        try { e.GameSav.LoadData(0); }
        catch(InvalidDataException) { rejected=true; }
        bool unchanged=beforeRejection.SequenceEqual(CoreSnapshot.Encode(e));
        bool fileUnchanged=invalidSlot.SequenceEqual(System.IO.File.ReadAllBytes(slot));
        Log(new{kind="production_snapshot_rejection",rejected,core_unchanged=unchanged,file_unchanged=fileUnchanged});
        if(!rejected||!unchanged||!fileUnchanged)throw new InvalidDataException("Invalid production snapshot did not reject transactionally");
        System.IO.File.WriteAllBytes(slot,validSlot);
        e.UiMgr.OpenGame();e.GameSav.LoadData(0);
        byte[] expected=Convert.FromBase64String(state.GetProperty("core_base64").GetString());
        byte[] observed=CoreSnapshot.Encode(e);
        bool coreEqual=expected.SequenceEqual(observed),identityEqual=Identity(e)==state.GetProperty("identity").GetString();
        System.IO.File.WriteAllBytes(Path.Combine(folder,"restart-core-observed.json"),observed);
        Log(new{kind="restart_reader_restored",command_index=commandIndex,messages=messageIndex,core_equal=coreEqual,
            identity_equal=identityEqual,identity=Identity(e),scope="Production GameSav.LoadData; observer counters only supplied by envelope"});
        if(!coreEqual||!identityEqual)throw new InvalidDataException("Fresh-process production restore differs");
        entered=true;saveDone=true;settled=0;
    }
    private void Fail(string reason,object details){if(done)return;done=true;Log(new{kind="incomplete",reason,details,command_index=commandIndex,messages=messageIndex,seconds=elapsed});GD.PushError(reason);GetTree().Quit(83);}
}
