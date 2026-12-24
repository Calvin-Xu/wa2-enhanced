// SPDX-License-Identifier: MIT
// Observation seam: records the real body/ruby draw submissions only while a
// fixture explicitly requests it. Ordinary drawing and parser state are unchanged.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public sealed class TrialTextGlyphCall
{
    public int? Codepoint {get;set;}
    public bool Shadow {get;set;}
    public bool Ruby {get;set;}
    public float[] Target {get;set;}
    public float[] Source {get;set;}
    public float Alpha {get;set;}
    public int AtlasIndex {get;set;}
}

public partial class Wa2Label
{
    private List<TrialTextGlyphCall> trialTextCalls;
    private Action<Wa2Label,CharRenderData,Rect2,Rect2,bool,bool> vectorPreparationObserver;
    // Visit the same current draw geometry once without constructing fixture
    // records, touching canvas commands or changing parser/reveal state.
    public void VisitVectorPreparation(Action<Wa2Label,CharRenderData,Rect2,Rect2,bool,bool> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        if(vectorPreparationObserver!=null||trialTextCalls!=null||trialBodyCalls!=null)
            throw new InvalidOperationException("Nested text probe");
        vectorPreparationObserver=observer;
        try
        {
            foreach(var glyph in _renderDatas)DrawChar(glyph);
        }
        finally{vectorPreparationObserver=null;}
    }
    public TrialTextGlyphCall[] TrialCaptureTextCalls(bool shadow)
    {
        if(trialTextCalls!=null||trialBodyCalls!=null||vectorPreparationObserver!=null)
            throw new InvalidOperationException("Nested text probe");
        trialTextCalls=new();
        try
        {
            foreach(var glyph in _renderDatas)DrawChar(glyph);
            return trialTextCalls.Where(r=>r.Shadow==shadow).ToArray();
        }
        finally{trialTextCalls=null;}
    }
    private bool TrialObserveTextRect(Rect2 target,Rect2 source,Color color,bool shadow,CharRenderData glyph,bool ruby,int cellSize)
    {
        if(vectorPreparationObserver!=null)
        {
            vectorPreparationObserver(this,glyph,target,source,ruby,shadow);
            return true;
        }
        if(trialTextCalls==null)return false;
        int index=glyph.AtlasIndex;
        Vector2 tile=new(index%80*cellSize,index/80*cellSize);
        trialTextCalls.Add(new(){Codepoint=glyph.UnicodeCodepoint,Shadow=shadow,Ruby=ruby,Alpha=color.A,
            AtlasIndex=(int)(source.Position.X/cellSize)+80*(int)(source.Position.Y/cellSize),
            Target=new[]{target.Position.X,target.Position.Y,target.End.X,target.End.Y},
            Source=new[]{source.Position.X-tile.X,source.Position.Y-tile.Y,source.End.X-tile.X,source.End.Y-tile.Y}});
        return true;
    }
    private void TrialSubmitRubyRect(Texture2D texture,Rect2 target,Rect2 source,Color color,bool shadow,CharRenderData glyph)
    {
        if(!TrialObserveTextRect(target,source,color,shadow,glyph,true,24) &&
            !EnhancedVectorText.TryDraw(this,target,source,color,shadow,glyph,true,24))
            DrawTextureRectRegion(texture,target,source,color);
    }
}
