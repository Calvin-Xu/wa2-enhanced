// SPDX-License-Identifier: MIT
// Independently authored state contract for the measured outer-loop interval.
using System;

public static class CoreScheduler
{
    public sealed class State
    {
        public int Signal { get; set; }
        public int CatchupCount { get; set; }
        public int ResidualMilliseconds { get; set; }
        public int NextTimestampMilliseconds { get; set; }
        public int EarlyReturnBlock { get; set; }
        public int LastUpdateResult { get; set; }
    }

    public readonly record struct Decision(bool EarlyReturn, int? DrawMode);

    public static void Validate(State state)
    {
        ArgumentNullException.ThrowIfNull(state);
        // All six original fields are signed/raw 32-bit cells. Do not reject
        // a saved bit pattern merely because normal startup initializes zero.
    }

    public static void SignalRunEx(State state)
    {
        Validate(state);
        state.Signal=1;
    }

    // The callback is the normal-mode GetSkip query, not GetSkip2. Its gate
    // clearing side effect occurs before testing LastUpdateResult == 3.
    public static bool ShouldUpdate(State state,int nowMilliseconds,Func<bool> normalSkipQuery)
    {
        Validate(state);
        ArgumentNullException.ThrowIfNull(normalSkipQuery);
        if(state.NextTimestampMilliseconds==0)state.NextTimestampMilliseconds=nowMilliseconds;
        return state.NextTimestampMilliseconds<=nowMilliseconds||state.EarlyReturnBlock!=0||
            normalSkipQuery()&&state.LastUpdateResult==3;
    }

    public static Decision ConsumeAfterUpdate(State state,int nowMilliseconds,int rate,int updateResult)
    {
        Validate(state);
        // The numeric partition is exhaustive for clamped elapsed milliseconds
        // at these measured rates. Other x87 rate domains need their own oracle.
        if(rate is not (30 or 60 or 120 or 144))
            throw new ArgumentOutOfRangeException(nameof(rate),"Unmeasured scheduler rate");
        state.LastUpdateResult=updateResult;
        if(state.CatchupCount>0&&state.Signal==0&&state.EarlyReturnBlock==0)
        {
            state.CatchupCount--;
            return new(true,null);
        }
        int signal=state.Signal;
        int elapsed=Math.Clamp(unchecked(nowMilliseconds-state.NextTimestampMilliseconds),0,100);
        double interval=1000.0/rate;
        state.CatchupCount=(int)(elapsed/interval);
        state.ResidualMilliseconds=(int)(elapsed-state.CatchupCount*interval);
        if(signal!=0)
        {
            state.CatchupCount=0;
            state.ResidualMilliseconds=0;
        }
        state.Signal=0;
        // This assignment is measured in a second interval after clock/stats.
        // It is not a request to render, sleep or advance the interpreter here.
        state.NextTimestampMilliseconds=unchecked(nowMilliseconds+1000/rate);
        return new(false,signal==2?2:0);
    }
}
