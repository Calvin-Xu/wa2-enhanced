// SPDX-License-Identifier: MIT
// Original-derived draw submissions for authored CP932 body glyphs. See
// native_font_sizes.py; no proprietary source, text or bitmap is embedded.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

public sealed class TrialBodyGlyphCall
{
    public int? Codepoint {get;set;}
    public bool Shadow {get;set;}
    public float[] Target {get;set;}
    public float[] Source {get;set;}
}

public partial class Wa2Label
{
    // Original parser observations: ASCII and the B1..DD byte range only.
    // Do not extend this to every Unicode halfwidth character by assumption.
    private static bool TrialIsHalfWidth(char glyph) =>
        glyph is >= '\u0020' and <= '\u007e' or >= '\uff71' and <= '\uff9d';
    public const bool TrialBodyGlyphsEnabled=true;
    private List<TrialBodyGlyphCall> trialBodyCalls;
    public TrialBodyGlyphCall[] TrialCaptureBodyCalls(bool shadow)
    {
        if(trialBodyCalls!=null||trialTextCalls!=null||vectorPreparationObserver!=null)
            throw new InvalidOperationException("Nested glyph probe");
        trialBodyCalls=new();
        try
        {
            foreach(var glyph in _renderDatas)DrawChar(glyph);
            return trialBodyCalls.Where(r=>r.Shadow==shadow).ToArray();
        }
        finally {trialBodyCalls=null;}
    }
    private void TrialSubmitBodyRect(Texture2D texture,Rect2 target,Rect2 source,Color color,bool shadow,CharRenderData glyph)
    {
        if(TrialObserveTextRect(target,source,color,shadow,glyph,false,Rect1Size))return;
        if(trialBodyCalls!=null)
        {
            int index=glyph.AtlasIndex;Vector2 tile=new(index%80*Rect1Size,index/80*Rect1Size);
            Vector2 start=source.Position-tile,end=source.End-tile;
            trialBodyCalls.Add(new(){Codepoint=glyph.UnicodeCodepoint,Shadow=shadow,
                Target=new[]{target.Position.X,target.Position.Y,target.End.X,target.End.Y},
                Source=new[]{start.X,start.Y,end.X,end.Y}});
            return;
        }
        if (!EnhancedVectorText.TryDraw(this,target,source,color,shadow,glyph,false,Rect1Size))
            DrawTextureRectRegion(texture,target,source,color);
    }
    private bool TrialDrawMeasuredBody(CharRenderData glyph,int index)
    {
        if(!TrialBodyGlyphsEnabled||!MeasuredFontLayout||DescriptorMetric<8||DescriptorMetric>56||glyph.Size<8||glyph.Size>56||
            BodySourceSize is not (32 or 34)||Rect1Size!=40)return false;
        int size=glyph.Size,x=glyph.X-4,denominator=DescriptorMetric;
        int y=glyph.Y+((glyph.SourceUnit?.HalfWidth??TrialIsHalfWidth(glyph.Chr)) ? 0 : (denominator-size)/2);
        // Original stores the quotient as binary32 before the subsequent
        // x87 products. E.g. descriptor 20 / F36 gives a 71px shadow, not 72.
        double scale=(float)((double)size/denominator);
        Vector2 tile=new(index%80*Rect1Size,index/80*Rect1Size);
        if(Shadow)
        {
            int extent=(int)(40*scale);
            TrialSubmitBodyRect(ShadowTexture,new Rect2(x,y-4,extent,extent),new Rect2(tile,new Vector2(40,40)),
                new Color(ShadowColor.R,ShadowColor.G,ShadowColor.B,glyph.Alpha),true,glyph);
        }
        int margin=(40-BodySourceSize)/2;
        int first=(int)(margin*scale),last=(int)((margin+BodySourceSize)*scale);
        // Truncate each combined endpoint, including the vertical baseline.
        // F40 and F44 distinguish this from rounding the inset separately or
        // clamping negative positions to zero.
        // Translation before truncation is observable when a scaled inset
        // crosses zero (e.g. 34px crop inside F36). Node2D transforms happen
        // afterward and cannot stand in for the supplied parser origin.
        int top=(int)(y+ParserOrigin.Y+margin*scale)-ParserOrigin.Y-4;
        int bottom=(int)(y+ParserOrigin.Y+(margin+BodySourceSize)*scale)-ParserOrigin.Y-4;
        TrialSubmitBodyRect(FontTexture,new Rect2(x+first,top,last-first,bottom-top),
            new Rect2(tile+new Vector2(margin,margin),new Vector2(BodySourceSize,BodySourceSize)),
            new Color(Color.R,Color.G,Color.B,glyph.Alpha),false,glyph);
        return true;
    }
}

public static class TrialBodyGlyphProbe
{
    public static void Run()
    {
        string path=Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"),OS.GetEnvironment("WA2_TRIAL_RUN"),"native-font-sizes.json");
        using var oracle=JsonDocument.Parse(System.IO.File.ReadAllText(path));
        // This fixture runs before an engine singleton exists. Use its exact
        // decoder/map operation without fabricating a gameplay engine.
        string map=new Wa2Encoding().GetString(Godot.FileAccess.GetFileAsBytes("res://assets/font.map")).Replace("\n", "").Replace("\r", "");
        for(int i=0;i<map.Length;i++)Wa2Def.FontMap.TryAdd(map[i],i);
        int count=0;
        foreach(var row in oracle.RootElement.GetProperty("cases").EnumerateArray())
        {
            bool shadow=row.GetProperty("shadow").GetBoolean();string text=row.GetProperty("text").GetString();
            var label=new Wa2Label{ParagraphSpacing=14,Shadow=shadow};
            try
            {
                label.SetText(text);
                var calls=label.TrialCaptureBodyCalls(shadow);
                TrialAssets.Log(new{kind="body_glyph",id=row.GetProperty("id").GetInt32(),shadow,text,calls});count++;
            }
            finally {label.Free();}
        }
        TrialAssets.Log(new{kind="body_glyph_complete",cases=count,repair=Wa2Label.TrialBodyGlyphsEnabled});
    }
}
