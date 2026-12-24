// SPDX-License-Identifier: MIT
// Independently authored containment for a reproduced native keyboard-focus bug.
// Defaulting to Cancel is a native policy; original default-button parity is unknown.
using Godot;
using System.Collections.Generic;

public sealed class TrialModalFocus
{
    public const bool Enabled=true;
    private UIConfirm modal;
    private Control manager, previous;
    private Control.FocusBehaviorRecursiveEnum managerBehavior, modalBehavior;
    private Control.FocusModeEnum modalMode;
    private readonly List<Control> explicitOverrides=new();
    private bool active;

    private static IEnumerable<Control> Controls(Node node)
    {
        if(node is Control control)yield return control;
        foreach(Node child in node.GetChildren())foreach(var item in Controls(child))yield return item;
    }
    public void Begin(UIConfirm dialog)
    {
        if(!Enabled)return;
        if(active)End();
        modal=dialog;manager=dialog._engine.UiMgr;previous=dialog.GetViewport().GuiGetFocusOwner();
        managerBehavior=manager.FocusBehaviorRecursive;modalBehavior=modal.FocusBehaviorRecursive;modalMode=modal.FocusMode;
        // Explicit enabled descendants could bypass the manager's inherited lock.
        foreach(var control in Controls(manager))
            if(control!=manager&&control!=modal&&!modal.IsAncestorOf(control)&&
                control.FocusBehaviorRecursive==Control.FocusBehaviorRecursiveEnum.Enabled)
            {explicitOverrides.Add(control);control.FocusBehaviorRecursive=Control.FocusBehaviorRecursiveEnum.Inherited;}
        manager.FocusBehaviorRecursive=Control.FocusBehaviorRecursiveEnum.Disabled;
        modal.FocusBehaviorRecursive=Control.FocusBehaviorRecursiveEnum.Enabled;
        modal.FocusMode=Control.FocusModeEnum.All;
        Link(modal.ConfirmBtn,modal.CancelBtn);Link(modal.CancelBtn,modal.ConfirmBtn);Link(modal,modal);
        active=true;
    }
    private static void Link(Control from,Control to)
    {
        NodePath path=from.GetPathTo(to);from.FocusNext=path;from.FocusPrevious=path;
        foreach(Side side in new[]{Side.Left,Side.Right,Side.Top,Side.Bottom})from.SetFocusNeighbor(side,path);
    }
    public void Focus()
    {
        if(!Enabled||!active||!modal.IsVisibleInTree())return;
        if(modal.ConfirmMessage.IsVisibleInTree())modal.CancelBtn.GrabFocus();
        else modal.GrabFocus(); // A success tip has no buttons; retain focus inside it.
    }
    public void End()
    {
        if(!active)return;
        active=false;
        if(GodotObject.IsInstanceValid(manager))manager.FocusBehaviorRecursive=managerBehavior;
        if(GodotObject.IsInstanceValid(modal)){modal.FocusBehaviorRecursive=modalBehavior;modal.FocusMode=modalMode;}
        foreach(var control in explicitOverrides)if(GodotObject.IsInstanceValid(control))
            control.FocusBehaviorRecursive=Control.FocusBehaviorRecursiveEnum.Enabled;
        explicitOverrides.Clear();
        if(GodotObject.IsInstanceValid(previous)&&previous.IsVisibleInTree()&&
            previous.GetFocusModeWithOverride()!=Control.FocusModeEnum.None)previous.GrabFocus();
        previous=null;
    }
}
