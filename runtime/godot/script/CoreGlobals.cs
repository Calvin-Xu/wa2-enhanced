// SPDX-License-Identifier: MIT
// Independent parser for the measured type-3 global declaration profile.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

public static class CoreGlobals
{
    public static int[] Parse(byte[] bytes, Encoding encoding)
    {
        if(bytes==null || bytes.Length>65536)throw new InvalidDataException("Global declaration size");
        string text=encoding.GetString(bytes);
        if(!text.EndsWith("\r\n",StringComparison.Ordinal))throw new InvalidDataException("Global line ending");
        string[] rows=text[..^2].Split("\r\n",StringSplitOptions.None);
        if(rows.Length!=29)throw new InvalidDataException("Global declaration count");
        int[] values=new int[rows.Length];var names=new HashSet<string>(StringComparer.Ordinal);
        for(int i=0;i<rows.Length;i++)
        {
            string[] fields=rows[i].Split(',');
            if(fields.Length!=3 || fields[0]!="3" || fields[1].Length==0 || !names.Add(fields[1]) ||
               !int.TryParse(fields[2],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out values[i]))
                throw new InvalidDataException("Unmeasured global declaration");
        }
        return values;
    }
    public static int[] LoadFresh(string component,Encoding encoding)
    {
        string expected=component switch {
            "base"=>"e3200f57f456ef21e293236f74eac7855f4790c431018e20f68083ed6886a9ef",
            "special"=>"28ee8fb17fffadc8fc2e9f3f7842b3cc314a281035ccbc5601ea6eccecd25505",
            _=>throw new InvalidDataException("Unknown global component")
        };
        byte[] bytes=Wa2Resource.LoadFileBuffer("Global.vrb");
        if(bytes==null || CoreScriptCatalog.Hash(bytes)!=expected)throw new InvalidDataException("Global declaration identity differs");
        return Parse(bytes,encoding);
    }
    public static int[] LoadInitial(string component,Encoding encoding)
    {
        int[] values=LoadFresh(component,encoding);
        byte[] debug=Wa2Resource.LoadFileBuffer("GlobalDebug.dat");
        if(debug==null)return values; // Original absent-file branch.
        string expected=component switch {
            "base"=>"6b1e73a0094b7b812d3b9e22cffb4f8239319847522c4fa103753b6950020f93",
            "special"=>"49302f912841e01499bb04d1cf9c944400543f5c69e430e95a586e20c2c7a0ac",
            _=>throw new InvalidDataException("Unknown global component")
        };
        if(debug.Length<4 || CoreScriptCatalog.Hash(debug)!=expected)
            throw new InvalidDataException("Unmeasured GlobalDebug.dat identity");
        // Original loader fifth argument zero enables this optional overlay.
        // Shipped base has zero rows; Special disables its one stored row.
        // Do not silently treat changed/active overlays as declared defaults.
        short count=BitConverter.ToInt16(debug,0),enabled=BitConverter.ToInt16(debug,2);
        if(enabled!=0 && count>0)
            throw new InvalidDataException("Active global debug overlays are outside the pinned profile");
        return values;
    }
}
