// SPDX-License-Identifier: MIT
// Independently authored from bounded original-loader experiments.
// Indexed BMP masks use palette blue; 32-bit masks use their stored alpha.
// The existing shaders consume red, so expose the measured value as RGB.
using Godot;
using System;
using System.IO;

public static class TrialMask
{
    public static Image Decode(byte[] raw)
    {
        if (raw.Length < 54 || raw[0] != 'B' || raw[1] != 'M' ||
            BitConverter.ToUInt32(raw, 2) != raw.Length || BitConverter.ToUInt32(raw, 14) != 40 ||
            BitConverter.ToUInt16(raw, 26) != 1 || BitConverter.ToUInt32(raw, 30) != 0)
            throw new InvalidDataException("Unsupported transition BMP header");
        int width=BitConverter.ToInt32(raw,18), signedHeight=BitConverter.ToInt32(raw,22);
        int bits=BitConverter.ToUInt16(raw,28), offset=checked((int)BitConverter.ToUInt32(raw,10));
        if (width<=0 || signedHeight==0 || signedHeight==int.MinValue ||
            (bits!=8 && bits!=32) || (bits==8 && width%4!=0) || offset<54 || offset>raw.Length)
            throw new InvalidDataException("Unsupported transition BMP layout");
        int height=Math.Abs(signedHeight);
        long count=(long)width*height, stride=(long)width*(bits/8);
        if (count>32*1024*1024 || offset+stride*height>raw.Length ||
            (bits==8 && ((offset-54)%4!=0 || offset-54>1024)))
            throw new InvalidDataException("Transition BMP exceeds bounds");
        byte[] rgb=new byte[checked((int)count*3)];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {
            int source=checked(offset+(int)((signedHeight>0 ? height-1-y : y)*stride)+x*(bits/8));
            int pixel=bits==8 ? 54+4*raw[source] : source+3;
            if(bits==8 && pixel+4>offset)throw new InvalidDataException("Transition palette index exceeds bounds");
            byte value=raw[pixel];int dest=3*(y*width+x);
            rgb[dest]=rgb[dest+1]=rgb[dest+2]=value;
        }
        return Image.CreateFromData(width,height,false,Image.Format.Rgb8,rgb);
    }
    public static Texture2D Load(int id)
    {
        string path=$"f0{id:D3}.bmp";
        byte[] raw=Wa2Resource.LoadFileBuffer(path) ?? throw new FileNotFoundException("Missing transition mask: "+path);
        using var image=Decode(raw);
        var texture=ImageTexture.CreateFromImage(image);texture.ResourceName=path;
        return texture;
    }
}
