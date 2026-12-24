// SPDX-License-Identifier: MIT
// Semantic text and original encoded glyph identity are separate values.
// Numeric mapping facts come from the two pinned original Japanese executables.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

public sealed class JapaneseTextUnit
{
    public int ByteOffset { get; }
    public int ByteLength { get; }
    public int CodeUnit { get; }
    public int LookupUnit { get; }
    public int? UnicodeCodepoint { get; }
    public bool HalfWidth { get; }
    public int AtlasIndex => JapaneseGlyphMap.Lookup(LookupUnit);
    internal JapaneseTextUnit(int offset,int length,int code,int lookup,int? unicode,bool half)
    {ByteOffset=offset;ByteLength=length;CodeUnit=code;LookupUnit=lookup;UnicodeCodepoint=unicode;HalfWidth=half;}
}

public sealed class JapaneseTextSource
{
    private static readonly Encoding Strict;
    private static readonly Encoding Semantic;
    private readonly byte[] bytes;
    private readonly JapaneseTextUnit[] units;
    public string Text { get; }
    // This is an internal lexer token sequence, never exposed as dialogue,
    // saved semantic text, or study/lookup text. Missing Unicode equivalence
    // has a replacement token while the exact encoded unit selects the glyph.
    internal string ParserTokens { get; }
    public int Count => units.Length;
    public JapaneseTextUnit this[int index] => units[index];
    public byte[] CopyBytes() => (byte[])bytes.Clone();
    public bool HasTerminalPairPadding { get; }
    static JapaneseTextSource()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Strict=Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        Semantic=Encoding.GetEncoding(932,EncoderFallback.ReplacementFallback,new DecoderReplacementFallback("\ufffd"));
    }
    // Microsoft CP932 table 2.01 aliases. The pinned .NET 9.0.20 strict
    // decoder rejects these valid alternate spellings; byte glyph identity
    // must still remain distinct from their canonical Unicode spelling.
    // https://www.unicode.org/Public/MAPPINGS/VENDORS/MICSFT/WINDOWS/CP932.TXT
    private static int AliasCanonical(int code) => code is >=0xfa4a and <=0xfa53
        ? 0x8754+code-0xfa4a : code switch
        {0xfa54=>0x81ca,0xfa58=>0x878a,0xfa59=>0x8782,0xfa5a=>0x8784,0xfa5b=>0x81e6,_=>code};
    private static string DecodeSemantic(byte[] raw)
    {
        byte[] normalized=(byte[])raw.Clone();
        for(int i=0;i<raw.Length;i++)
        {
            int first=raw[i];
            if(!(first is >=0x81 and <=0x9f or >=0xe0 and <=0xfc) || i+1>=raw.Length)continue;
            int code=(first<<8)|raw[i+1],canonical=AliasCanonical(code);
            if(canonical!=code){normalized[i]=(byte)(canonical>>8);normalized[i+1]=(byte)canonical;}
            i++;
        }
        return Semantic.GetString(normalized);
    }
    private JapaneseTextSource(byte[] raw,string semantic)
    {
        if(raw.Length>65536 || Array.IndexOf(raw,(byte)0)>=0)
            throw new InvalidDataException("Text source exceeds its bounded NUL-free span");
        bytes=(byte[])raw.Clone();Text=semantic;
        var parsed=new List<JapaneseTextUnit>();var tokens=new StringBuilder();
        for(int offset=0;offset<bytes.Length;)
        {
            int first=bytes[offset];bool half=first<128 || first>=0xb1&&first<=0xdd;
            int length=half?1:Math.Min(2,bytes.Length-offset);
            int second=length==2?bytes[offset+1]:0;
            int code=half ? (first<128?first:0xff00|first) : first|(second<<8);
            int lookup=half?code:(first<<8)|second;
            int? unicode=null;
            try {
                int canonical=AliasCanonical(lookup);
                string s=canonical==lookup ? Strict.GetString(bytes,offset,length) :
                    Strict.GetString(new[]{(byte)(canonical>>8),(byte)canonical});
                if(s.Length==1 && (half || length==2))unicode=s[0];}
            catch(DecoderFallbackException) { }
            // The original supplied-string fixtures have NUL padding. Keep
            // that terminal pair visible in the model; never read past raw.
            if(!half && length==1)HasTerminalPairPadding=true;
            parsed.Add(new JapaneseTextUnit(offset,length,code,lookup,unicode,half));
            tokens.Append(unicode.HasValue?(char)unicode.Value:'\ufffd');
            offset+=length;
        }
        units=parsed.ToArray();ParserTokens=tokens.ToString();
    }
    public static JapaneseTextSource FromBytes(byte[] raw)
    {
        if(raw==null || raw.Length>65536 || Array.IndexOf(raw,(byte)0)>=0)
            throw new InvalidDataException("Text source exceeds its bounded NUL-free span");
        return new(raw,DecodeSemantic(raw));
    }
    public static JapaneseTextSource FromText(string text) => new(Strict.GetBytes(text),text);
    public static bool TryFromText(string text,out JapaneseTextSource source)
    {
        try {source=FromText(text);return true;}
        catch(EncoderFallbackException) {source=null;return false;}
    }
    public static JapaneseTextSource MatchOrCreate(string text,JapaneseTextSource source)
    {
        text??="";
        if(source!=null && source.Text!=text)throw new InvalidDataException("Encoded and semantic text disagree");
        if(source==null)TryFromText(text,out source);
        return source;
    }
    public static JapaneseTextSource Concat(params JapaneseTextSource[] values)
    {
        if(values==null || values.Any(v=>v==null) || values.Sum(v=>(long)v.bytes.Length)>65536)
            throw new InvalidDataException("Encoded concatenation budget/source");
        return FromBytes(values.SelectMany(v=>v.bytes).ToArray());
    }
    public bool ByteEquals(JapaneseTextSource other)=>other!=null && bytes.AsSpan().SequenceEqual(other.bytes);
    public static List<JapaneseTextSource> SplitCatalog(byte[] catalog)
    {
        if(catalog==null || catalog.Length>16*1024*1024)throw new InvalidDataException("Text catalog budget");
        var result=new List<JapaneseTextSource>();int start=0;
        for(int i=0;i<=catalog.Length;i++)
            if(i==catalog.Length || catalog[i]==0x2c)
            {
                if(result.Count>=100000)throw new InvalidDataException("Text catalog entry budget");
                result.Add(FromBytes(catalog.AsSpan(start,i-start).ToArray()));start=i+1;
            }
        return result;
    }
}

public partial class Wa2Label
{
    private JapaneseTextSource textSource;
    private string layoutText="";
    public JapaneseTextSource EncodedTextSource { get {PrepareTextSource();return textSource;} }
    private void PrepareTextSource()
    {
        if(textSource==null)JapaneseTextSource.TryFromText(Text,out textSource);
        layoutText=textSource?.ParserTokens??Text;
    }
    public TextParseResult SetEncodedText(JapaneseTextSource source,int progress=-1)
    {
        AssignEncodedText(source);return Update(progress);
    }
    public void AssignEncodedText(JapaneseTextSource source)
    {
        if(source==null)throw new ArgumentNullException(nameof(source));
        Text=source.Text;textSource=source;
    }
    public void AssignTextValue(string text,JapaneseTextSource source)
    {
        source=JapaneseTextSource.MatchOrCreate(text,source);
        if(source==null)Text=text;else AssignEncodedText(source);
    }
    private CharRenderData SourceGlyph(int index,int x,int y,int size,int progress) =>
        new(layoutText[index],x,y,size,progress){SourceUnit=textSource==null?null:textSource[index]};

    // Measured original encoded lookahead, not a general Unicode line-break
    // classifier. Tags between the edge and the glyph interrupt this test.
    // See font-wrap-cases-v1.json for both executable identities and controls.
    private bool FollowingGlyphHangs(int index, ref bool alreadyHanging)
    {
        if(textSource==null || index+1>=textSource.Count)return false;
        int next=textSource[index+1].LookupUnit;
        // One restricted glyph may overhang. Further ideographic spaces
        // continue that overhang; a second punctuation/kana glyph does not.
        if(alreadyHanging)return next==0x8140;
        bool hangs=next is
            0x8142 or 0x8141 or 0x8148 or 0x8149 or 0x8140 or
            0x816a or 0x8176 or 0x8178 or 0x82e1 or 0x82e3 or
            0x82e5 or 0x82c1 or 0xf044 or 0xf043 or 0xf042 or
            0xf041 or 0xf045 or 0xf040;
        if(hangs)alreadyHanging=true;
        return hangs;
    }
}
