// SPDX-License-Identifier: MIT
// Measured original script-number conversion and choice table fallback.
using System;
public static class CoreScriptNumber
{
    public static int Parse(string text)
    {
        if(string.IsNullOrEmpty(text))return 0;
        int pos=0;bool negative=text[0]=='-';if(negative)pos++;
        uint value=0;
        while(pos<text.Length && text[pos]>='0' && text[pos]<='9')
            value=unchecked(value*10+(uint)(text[pos++]-'0'));
        return unchecked((int)(negative?0-value:value));
    }
    public static int ChoiceSlot(string script,int argument)
    {
        int position=Array.IndexOf(Wa2Def.SelectScript,Parse(script));
        return position<0?992:unchecked(900+4*position+argument);
    }
}
