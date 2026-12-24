// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for measured original ANI parsing and phase; see ../UPSTREAM.json.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;

public struct FrameInfo
{
    public int TextureIdx;
    public int DurationFrame;
}

// The measured resources have one 60-Hz sequence containing a simple image
// loop. Reject other programs explicitly rather than interpreting control
// records as images. This is not a general ANI instruction interpreter.
public sealed class BmpAnimationData
{
    public readonly List<Rect2> Rectangles = new();
    public readonly List<FrameInfo> Frames = new();
    public string TexturePath;
    private static void Require(bool valid,string detail)
    {if(!valid)throw new InvalidDataException("ANI: "+detail);}
    public static BmpAnimationData Parse(byte[] data)
    {
        Require(data!=null&&data.Length>=60,"header");
        Require(data[0]=='I'&&data[1]=='N'&&data[2]=='A'&&data[3]=='S',"signature");
        int rate=BitConverter.ToInt32(data,20),images=BitConverter.ToInt32(data,24);
        Require(rate==60&&images is >0 and <=4096,"supported rate and image extent");
        Require(BitConverter.ToInt32(data,28)==1&&BitConverter.ToInt32(data,32)==1,"single sequence and atlas");
        long sequence=36L+images*64L;
        Require(sequence+8<data.Length,"image table bounds");
        int count=BitConverter.ToInt32(data,(int)sequence+4);
        Require(count is >=3 and <=65536,"command count");
        long end=sequence+8+(count+1L)*8;
        Require(end<data.Length&&data.Length-end<=256,"program and filename bounds");
        int program=(int)sequence+8;
        ushort U16(int offset)=>BitConverter.ToUInt16(data,offset);
        Require(U16(program)==2&&U16(program+2)==0&&U16(program+4)>0&&U16(program+6)==0,"simple loop prefix");
        int close=program+(count-1)*8;
        Require(U16(close)==3&&BitConverter.ToUInt16(data,close+2)==0&&BitConverter.ToUInt32(data,close+4)==0,"loop terminator");
        Require(BitConverter.ToUInt64(data,close+8)==0,"sequence terminator");
        var result=new BmpAnimationData();
        for(int i=0;i<images;i++)
        {
            int at=36+i*64+48;
            int x=BitConverter.ToInt16(data,at),y=BitConverter.ToInt16(data,at+2);
            int w=BitConverter.ToInt16(data,at+4),h=BitConverter.ToInt16(data,at+6);
            // page_01 contains one explicitly empty image. A zero rectangle
            // means no sprite, not Godot AtlasTexture's default whole atlas.
            Require(x>=0&&y>=0&&((w>0&&h>0)||(w==0&&h==0)),"image rectangle");result.Rectangles.Add(new(x,y,w,h));
        }
        for(int i=1;i<count-1;i++)
        {
            int at=program+i*8;
            Require(U16(at)==1&&U16(at+2)<images&&U16(at+4)>0&&U16(at+6)==0,"image command");
            result.Frames.Add(new(){TextureIdx=U16(at+2),DurationFrame=U16(at+4)});
        }
        int nameStart=(int)end;
        Require(data[^1]==0&&Array.IndexOf(data,(byte)0,nameStart)==data.Length-1,"terminated image filename");
        result.TexturePath=Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)
            .GetString(data,nameStart,data.Length-nameStart-1);
        Require(result.TexturePath.EndsWith(".tga",StringComparison.OrdinalIgnoreCase)&&
            !result.TexturePath.Contains('/')&&!result.TexturePath.Contains('\\')&&!result.TexturePath.Contains(':')&&
            !result.TexturePath.Contains(".."),"local TGA name");
        return result;
    }
}

public partial class BmpAnime : Wa2Sprite
{
    public List<AtlasTexture> Textures = new();
    public List<FrameInfo> FrameInfos = new();
    public int CurFrameIdx;
    public int NextFrame;
    public string AniPath;
    private bool firstUpdate=true;
    public BmpAnime(string aniPath)
    {
        Path=aniPath;AniPath=aniPath;
        var data=BmpAnimationData.Parse(Wa2Resource.LoadFileBuffer(aniPath));
        var atlas=GD.Load<Texture2D>("res://assets/grp/"+System.IO.Path.ChangeExtension(data.TexturePath,"wa2tex"));
        if(atlas==null)throw new InvalidDataException("ANI atlas unavailable");
        foreach(var rect in data.Rectangles)
        {
            if(rect.End.X>atlas.GetWidth()||rect.End.Y>atlas.GetHeight())throw new InvalidDataException("ANI atlas rectangle bounds");
            if(rect.Size==Vector2.Zero){Textures.Add(null);continue;}
            Textures.Add(new(){Atlas=atlas,Region=rect});
        }
        FrameInfos.AddRange(data.Frames);
    }
    public override void _PhysicsProcess(double delta)
    {
        // The first original update enters the first image record. Its full
        // duration then elapses before the next image; subsequent loops do not
        // add another entry tick. Measured in both original binaries.
        if(firstUpdate){firstUpdate=false;return;}
        if(--NextFrame<=0)SetFrameInfo((CurFrameIdx+1)%FrameInfos.Count);
    }
    public override void _Ready(){SetFrameInfo(0);}
    public void SetFrameInfo(int idx)
    {
        FrameInfo frame=FrameInfos[idx];CurFrameIdx=idx;NextFrame=frame.DurationFrame;
        Texture=Textures[frame.TextureIdx];
    }
}
