// Independently authored command ABI, pinned to the original Japanese inventory.
// No presentation, media, query value or modal host is silently synthesized.
// Evidence: native-handler-boundaries-core-v1-matrix-03 plus dedicated call,
// numeric, choice, and Special-warning matrices. See docs/COMMAND_ABI.md.
using System;
using System.Collections.Generic;

public static class CoreCommandAbi
{
    public enum ResultMode { IntegerZero, HostInteger, HostFloat, RequesterZero, CallerZero, NoCompletion }
    public enum PollRule { None, PendingWhileZero, PendingWhileNonzero, PendingWhileMinusOne, UntilReplacement }
    public sealed record Binding(uint Function,int ArgumentCount,ResultMode Result,PollRule Poll,
        bool InitializeOnce,bool ModalDiagnostic,bool CompletionYields);
    public sealed record Decision(bool Pending,bool CompletionYields);

    // These are observed IDs only. Registered-but-unobserved declarations are
    // intentionally rejected rather than routed through an unmeasured fallback.
    private static readonly Dictionary<uint,int> ObservedBase=new()
    {
        [0]=2,
        [1]=2,
        [2]=1,
        [3]=0,
        [4]=1,
        [5]=0,
        [9]=1,
        [130]=3,
        [131]=3,
        [132]=1,
        [133]=3,
        [134]=0,
        [135]=0,
        [136]=2,
        [137]=2,
        [138]=5,
        [139]=6,
        [140]=2,
        [141]=2,
        [143]=2,
        [144]=1,
        [146]=9,
        [147]=9,
        [148]=9,
        [150]=5,
        [152]=5,
        [153]=4,
        [154]=8,
        [155]=6,
        [156]=3,
        [157]=1,
        [158]=4,
        [159]=1,
        [161]=2,
        [164]=2,
        [165]=6,
        [166]=2,
        [167]=3,
        [168]=2,
        [170]=1,
        [171]=2,
        [172]=2,
        [173]=6,
        [174]=5,
        [175]=0,
        [176]=8,
        [177]=7,
        [180]=1,
        [185]=4,
        [188]=3,
        [190]=5,
        [191]=4,
        [193]=2,
        [194]=3,
        [195]=0,
        [196]=1,
        [197]=0,
        [198]=1,
        [199]=2,
        [200]=1,
        [201]=3,
        [203]=5,
        [204]=0,
        [205]=0,
        [206]=0,
        [207]=0,
        [208]=4,
        [209]=1,
        [210]=5,
        [211]=7,
        [213]=0,
        [214]=2,
        [220]=1,
        [221]=2,
        [222]=0,
        [225]=11,
        [227]=11,
        [229]=7,
        [231]=6,
        [233]=2,
        [235]=3,
        [236]=4,
        [237]=0,
        [238]=0,
    };

    public static Binding Describe(bool special,uint function)
    {
        int argc;
        if(special&&function is 240 or 241 or 242)argc=1;
        else if(!ObservedBase.TryGetValue(function,out argc))
            throw new NotSupportedException($"Function {function} is outside the observed v1 profile");
        if(special&&function is 147 or 155 or 176 or 203)argc++;
        ResultMode result=function switch {
            0=>ResultMode.RequesterZero,1 or 2=>ResultMode.CallerZero,
            9=>ResultMode.HostFloat,198 or 204 or 205 or 206 or 209 or 222 or 238=>ResultMode.HostInteger,
            197=>ResultMode.NoCompletion,_=>ResultMode.IntegerZero
        };
        PollRule poll=function switch {
            130 or 131 or 134 or 135 or 140 or 175 or 194 or 236=>PollRule.PendingWhileZero,
            146 or 147 or 148 or 150 or 152 or 153 or 154 or 156 or 168 or 193 or 196 or 203 or 213 or 225 or 227 or 231 or 233=>PollRule.PendingWhileNonzero,
            209=>PollRule.PendingWhileMinusOne,197=>PollRule.UntilReplacement,_=>PollRule.None
        };
        bool init=function is 130 or 131 or 146 or 147 or 148 or 150 or 152 or 153 or 154 or 156 or 175 or 193 or 197 or 203 or 209 or 225 or 227 or 231 or 233;
        bool yields=function is 3 or 130 or 131 or 134 or 135 or 140 or 143 or 144 or 146 or 147 or 148 or 150 or 152 or 153 or 154 or 156 or 168 or 175 or 193 or 194 or 196 or 197 or 203 or 207 or 209 or 213 or 225 or 227 or 231 or 233 or 236;
        return new Binding(function,argc,result,poll,init,function is 4 or 240 or 241 or 242,yields);
    }

    // Integer arguments are already resolved by the declaration-driven layer.
    // Only integer control arguments are inspected here. The host supplies the
    // real query result, not a legacy handler's managed continuation Boolean.
    public static Decision Decide(bool special,uint function,IReadOnlyList<int> integerArguments,int hostPollValue)
    {
        Binding binding=Describe(special,function);
        if(integerArguments.Count!=binding.ArgumentCount)
            throw new ArgumentException("Resolved argument count differs from the pinned declaration");
        bool skipWait=function switch {
            154=>integerArguments[4]==3,156=>integerArguments[1]==3,
            225 or 227=>integerArguments[10]==0,231=>integerArguments[5]==0,
            233=>integerArguments[1]==0,_=>false
        };
        if(skipWait)return new Decision(false,false);
        bool pending=binding.Poll switch {
            PollRule.None=>false,PollRule.PendingWhileZero=>hostPollValue==0,
            PollRule.PendingWhileNonzero=>hostPollValue!=0,
            PollRule.PendingWhileMinusOne=>hostPollValue==-1,
            PollRule.UntilReplacement=>true,_=>throw new NotSupportedException()
        };
        return new Decision(pending,binding.CompletionYields);
    }
}
