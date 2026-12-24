// SPDX-License-Identifier: MIT
// Independent measured repair. See tools/native_font_oracle.py and its exact
// executable hashes. Descriptor/ruby extensions are measured in
// tools/fidelity_font_descriptors.py, with retained pre-repair observations.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public partial class Wa2Label
{
    private Texture2D trialRubyBody;
    private Texture2D trialRubyShadow;
    public CharRenderData[] TrialRubyRecords() => _renderDatas.Where(r=>r.Ruby).ToArray();

    private bool TrialAppendRuby(int parentStart, int parentEnd, int rowY, int size,
                                int alphaProgress, ref int cursor)
    {
        // The small atlas stays 24px even inside measured F8..F56 tags. Other
        // descriptor fonts, backward parent spans and one-byte annotations
        // retain the legacy path until independently measured.
        if (!MeasuredFontLayout || size<8 || size>56 || parentEnd<parentStart) return false;
        int end=layoutText.IndexOf('>',cursor+1), count=end-cursor-1;
        if (end<0 || count==0 || count>20) return false;
        string annotation=layoutText.Substring(cursor+1,count);
        var encoding=Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        try
        {
            if(textSource!=null)
            {
                for(int n=0;n<count;n++)
                    if(textSource[cursor+1+n].ByteLength!=2 || textSource[cursor+1+n].HalfWidth)return false;
            }
            else if (annotation.Any(c=>char.IsSurrogate(c) || encoding.GetByteCount(c.ToString())!=2)) return false;
        }
        catch (EncoderFallbackException) { return false; }
        // The original reserves a 16-pixel advance plus one extra 16-pixel
        // cell for the annotation. Positive spare width expands its advance;
        // overlong annotations stay centered at the minimum advance.
        int spare=(parentEnd-parentStart-16*(count+1))/2;
        int extra=spare>0 ? 2*spare/count : 0;
        int start=spare>0 ? extra/2 : spare;
        int x=parentStart+start+size/2-9;
        // Original 24x24 tiles, with the -4 body-crop origin conversion. Main
        // glyph source (4,4) is already accounted for by the existing label.
        for (int n=0;n<count;n++)
        {
            var glyph=SourceGlyph(cursor+1+n,x+n*(16+extra),rowY-17,24,alphaProgress);
            glyph.Ruby=true;_renderDatas.Add(glyph);
        }
        // Let the existing '>' branch pop the R tag on the next iteration.
        cursor=end-1;
        return true;
    }

    private void TrialDrawRuby(CharRenderData glyph, int atlasIndex)
    {
        var source=new Rect2((atlasIndex%80)*24,(atlasIndex/80)*24,24,24);
        var target=new Rect2(glyph.X,glyph.Y,24,24);
        if (Shadow)
            TrialSubmitRubyRect(trialRubyShadow,target,source,new Color(ShadowColor.R,ShadowColor.G,ShadowColor.B,glyph.Alpha),true,glyph);
        TrialSubmitRubyRect(trialRubyBody,target,source,new Color(Color.R,Color.G,Color.B,glyph.Alpha),false,glyph);
    }
}
