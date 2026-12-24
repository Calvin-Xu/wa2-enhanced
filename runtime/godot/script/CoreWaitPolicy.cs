// Independently authored from the original K poll matrix, not proprietary code.
// Evidence: native-k-policy-core-v1-original-01 (1,872 cases per original binary).
// A caller must supply the measured read-decision value for the actual line;
// mapping physical input and logical tick frequency is a separate host concern.
using System;

public static class CoreWaitPolicy
{
    public sealed class State
    {
        public int mode { get; set; }
        public int counter { get; set; }
        public int limit { get; set; }
        public int auto_enabled { get; set; }
        public int auto_counter { get; set; }
        public int auto_limit { get; set; }
        public int input_a { get; set; }
        public int input_b { get; set; }
        public int gate_a { get; set; }
        public int gate_b { get; set; }
        public int block { get; set; }
        public int option { get; set; }
        public int policy_flag { get; set; }
        public int override_flag { get; set; }
    }

    // This function is the normal-mode skip query used by K. Its short-circuit
    // order matters: testing a blocked skip query clears gate_b.
    public static bool Skip(State state,Func<bool> nextReadDecision)
    {
        if(state.mode!=0)return false;
        if(state.block!=0){state.gate_b=0;return false;}
        return (state.gate_a!=0||state.gate_b!=0)&&
            ((state.option&1)!=0||nextReadDecision());
    }

    public static bool Poll(State state,int argument,Func<bool> nextReadDecision)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(nextReadDecision);
        if(state.mode!=0)
        {
            if(state.counter>=state.limit){state.counter=0;return true;}
            state.counter=unchecked(state.counter+1);
            if((state.input_a!=0||state.gate_a!=0||state.gate_b!=0)&&nextReadDecision())
            {state.counter=0;return true;}
            return false;
        }
        if(argument==0&&state.auto_enabled!=0)
        {
            if(state.auto_counter>=state.auto_limit){state.auto_counter=0;return true;}
            state.auto_counter=unchecked(state.auto_counter+1);
            if(state.input_a!=0||Skip(state,nextReadDecision))state.auto_counter=0;
        }
        return state.input_a!=0||Skip(state,nextReadDecision)||state.input_b!=0;
    }
}
