// SPDX-License-Identifier: MIT
// Native slot extension. Preserves bytes without changing readable text or
// pretending to recover alternate spellings from older Unicode-only slots.
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

public static class SceneTextProvenance
{
    // Optional Enhanced metadata. It identifies actual Japanese dispatches,
    // never translated VM positions or guessed positions in legacy history.
    public sealed class Message
    {
        [JsonRequired] public string Component, Script, BnrSha256, TextSha256, SourceSha256;
        [JsonRequired] public uint Cursor, Function, ReadId, Flag;
        [JsonRequired] public int Slot;
        public Message Copy() => (Message)MemberwiseClone();
    }
    public sealed class MessageContext
    {
        [JsonRequired] public string TextSha256;
        [JsonRequired] public Message[] Messages;
        public MessageContext Copy() => new() { TextSha256=TextSha256, Messages=Messages.Select(m=>m.Copy()).ToArray() };
    }
    private static readonly Regex HashPattern = new("\\A[0-9a-f]{64}\\z");
    private static readonly Regex ScriptPattern = new("\\A[0-9]{4}(?:_[0-9]+)*\\z");
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool IsHash(string value)=>value!=null&&HashPattern.IsMatch(value);
    public static void ValidateContext(MessageContext context, JapaneseTextSource source)
    {
        if(context==null)return;
        if(source==null||!IsHash(context.TextSha256)||Hash(source.CopyBytes())!=context.TextSha256||
           context.Messages==null||context.Messages.Length is <1 or >32)
            throw new InvalidDataException("Scene message context extent or text identity");
        foreach(var m in context.Messages)
            if(m==null||m.Component is not ("base" or "special")||m.Script==null||!ScriptPattern.IsMatch(m.Script)||
               !IsHash(m.BnrSha256)||!IsHash(m.TextSha256)||!IsHash(m.SourceSha256)||m.Cursor<40||(m.Cursor&3)!=0||
               m.Function is not (130 or 131 or 133)||m.Flag>1||m.Slot is <0 or >99999)
                throw new InvalidDataException("Scene message context shape");
        if(context.Messages.Skip(1).Any(m=>m.Flag!=0))throw new InvalidDataException("Scene message append context");
    }
    public static void CaptureMessage(Wa2EngineMain engine, BacklogEntry entry)
    {
        // One bounded in-memory observation at the real message handler. An
        // unsupported expression/legacy append loses this optional provenance;
        // it never blocks Japanese rendering, progression, or ordinary saves.
        var previous=entry?.OriginalMessages;
        if(entry!=null)entry.OriginalMessages=null;
        var script=engine?.Script;
        if(entry?.TextSource==null||entry.TextSource.Text!=entry.Text||script==null||script.Exit||script.ScriptPos<40)return;
        string component=Godot.OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if(component is not ("base" or "special")||script.ScriptName==null||!ScriptPattern.IsMatch(script.ScriptName)||
           !IsHash(script.BnrSha256)||!IsHash(script.TextSha256)||script.ScriptPos>int.MaxValue)return;
        var binary=script.OriginalResourceForecastBinary.Span;
        int call=checked((int)script.ScriptPos)-8;
        if(call<32||call>binary.Length-8||script.Format==null||!script.Format.Boundaries.Contains((uint)call)||
           !script.Format.Boundaries.Contains((uint)(call-32)))return;
        uint Word(int offset)=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(script.OriginalResourceForecastBinary.Span.Slice(offset,4));
        uint function=Word(call+4);
        if(Word(call)!=4||function is not (130 or 131 or 133)||Word(call-32)!=3||Word(call-24)!=5||
           Word(call-20)!=3||Word(call-12)!=5||Word(call-8)!=3||Word(call-4)>1||
           Word(call-16)!=unchecked((uint)engine.CurMessageIdx))return;
        if(script.Command!=null&&script.Command.Function!=function)return;
        uint rawSlot=Word(call-28);
        if(script.TextSources==null||rawSlot>=script.TextSources.Count)return;
        var original=script.TextSources[(int)rawSlot]; if(original==null)return;
        byte[] actual=entry.TextSource.CopyBytes(), part=original.CopyBytes(); uint flag=Word(call-4);
        var message=new Message{Component=component,Script=script.ScriptName,BnrSha256=script.BnrSha256,
            TextSha256=script.TextSha256,Cursor=script.ScriptPos,Function=function,ReadId=Word(call-16),
            Flag=flag,Slot=(int)rawSlot,SourceSha256=Hash(part)};
        Message[] messages;
        if(actual.AsSpan().SequenceEqual(part))messages=new[]{message};
        else
        {
            if(flag!=0||previous?.Messages==null||previous.Messages.Length>=32||actual.Length<part.Length+2)return;
            int prefix=actual.Length-part.Length-2;
            if(actual[prefix]!=0x5c||actual[prefix+1]!=0x6b||!actual.AsSpan(prefix+2).SequenceEqual(part)||
               Hash(actual.AsSpan(0,prefix).ToArray())!=previous.TextSha256)return;
            messages=previous.Messages.Select(m=>m.Copy()).Append(message).ToArray();
        }
        entry.OriginalMessages=new(){TextSha256=Hash(actual),Messages=messages};
    }
    public sealed class Field
    {
        [JsonRequired] public string Text;
        [JsonRequired] public byte[] Bytes;
        public static Field From(string text,JapaneseTextSource source)
        {text??="";return new(){Text=text,Bytes=JapaneseTextSource.MatchOrCreate(text,source)?.CopyBytes()};}
        public JapaneseTextSource Source()=>Bytes==null?null:JapaneseTextSource.FromBytes(Bytes);
    }
    public sealed class History
    {
        [JsonRequired] public Field Name, Text;
        public MessageContext OriginalMessages;
    }
    public sealed class State
    {
        [JsonRequired] public Field Name, Dialogue;
        [JsonRequired] public History[] Backlogs;
        [JsonRequired] public Field[] Choices;
    }
    public static State Capture(Wa2EngineMain engine)=>new()
    {
        Name=Field.From(engine.AdvMain.NameLabel.Text,engine.AdvMain.NameLabel.EncodedTextSource),
        Dialogue=Field.From(engine.AdvMain.TextLabel.Text,engine.AdvMain.TextLabel.EncodedTextSource),
        Backlogs=engine.Backlogs.Select(b=>new History{Name=Field.From(b.Name,b.NameSource),Text=Field.From(b.Text,b.TextSource),
            OriginalMessages=b.OriginalMessages?.Copy()}).ToArray(),
        Choices=engine.SelectItems.Select(c=>Field.From(c.Text,c.TextSource)).ToArray()
    };
    private static void ValidateField(Field field)
    {
        if(field==null || field.Text==null || field.Text.Length>65536)throw new InvalidDataException("Scene text field shape");
        var source=field.Source();
        if(source!=null && source.Text!=field.Text || source==null && JapaneseTextSource.TryFromText(field.Text,out _))
            throw new InvalidDataException("Scene text byte/semantic identity");
        var label=new Wa2Label{Segment=-1};
        try{label.AssignTextValue(field.Text,source);label.Update(-1);}
        catch(Exception ex){throw new InvalidDataException("Scene encoded markup",ex);}
        finally{label.Free();}
    }
    public static void Validate(State state)
    {
        if(state==null)return;
        if(state.Backlogs==null || state.Backlogs.Length>256 || state.Choices==null || state.Choices.Length>3)
            throw new InvalidDataException("Scene text extent");
        ValidateField(state.Name);ValidateField(state.Dialogue);
        foreach(var row in state.Backlogs)
        {if(row==null)throw new InvalidDataException("Scene history text shape");ValidateField(row.Name);ValidateField(row.Text);
         ValidateContext(row.OriginalMessages,row.Text.Source());}
        foreach(var field in state.Choices)ValidateField(field);
    }
    public static void MatchFixed(Field source,string stored,int codeUnits)
    {
        string prefix=source.Text[..Math.Min(codeUnits,source.Text.Length)];
        if(prefix!=stored)throw new InvalidDataException("Scene text presentation/source mismatch");
    }
    public static void Match(Field source,string stored)
    {if(source.Text!=stored)throw new InvalidDataException("Scene history presentation/source mismatch");}
    public static void Restore(State state,Wa2EngineMain engine)
    {
        if(state==null)return; // Legacy v4 has no raw provenance to recover.
        // All fields and presentation relationships were checked before Reset.
        engine.AdvMain.NameLabel.AssignTextValue(state.Name.Text,state.Name.Source());
        engine.AdvMain.TextLabel.AssignTextValue(state.Dialogue.Text,state.Dialogue.Source());
        for(int i=0;i<state.Backlogs.Length;i++)
        {
            var row=engine.Backlogs[i];row.NameSource=state.Backlogs[i].Name.Source();row.TextSource=state.Backlogs[i].Text.Source();
            row.OriginalMessages=state.Backlogs[i].OriginalMessages?.Copy();
        }
        for(int i=0;i<state.Choices.Length;i++)
        {
            var row=engine.SelectItems[i];row.Text=state.Choices[i].Text;row.TextSource=state.Choices[i].Source();engine.SelectItems[i]=row;
        }
    }
}
