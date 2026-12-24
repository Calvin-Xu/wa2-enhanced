// SPDX-License-Identifier: MIT
// Independently authored from bounded original WAIT execution and live API
// observations. See docs/FIDELITY_AUTO.md. The host owns menus and voice state.
public static class CoreDialogueAuto
{
    public static bool Poll(CoreWaitPolicy.State state)
    {
        if(state.auto_enabled==0)return false;
        if(state.auto_counter>=state.auto_limit){state.auto_counter=0;return true;}
        state.auto_counter=unchecked(state.auto_counter+1);
        return false;
    }

    public static bool ConsumeReady(CoreWaitPolicy.State state,bool pollReady,bool voiceReady)
    {
        if(state.auto_enabled==0||!voiceReady||(!pollReady&&state.auto_counter<state.auto_limit))return false;
        if(state.auto_counter>=state.auto_limit)state.auto_counter=0;
        return true;
    }
}
