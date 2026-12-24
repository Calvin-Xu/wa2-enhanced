// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese UI; see ../UPSTREAM.json and ../NOTICE.
using System;
using System.Security.Cryptography.X509Certificates;
using Godot;
public partial class UIConfirm : Control
{
  private readonly TrialModalFocus trialFocus=new();
  private Node2D originalConfirm,originalTip;
  private bool failureVisible;
  private ulong requestId;
  private Action confirmAction;
  [Export]
  public Wa2Button ConfirmBtn;
  [Export]
  public Wa2Button CancelBtn;
  [Export]

  public Label ConfirmLabel;
  [Export]
  public Control ConfirmMessage;
  [Export]
  public Control TipMessage;
  [Export]
  public Label TipLabel;
  public Wa2EngineMain _engine;
  public override void _Ready()
  {
    _engine = Wa2EngineMain.Engine;
    if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" &&
        _engine.Lang == Wa2EngineMain.Language.JP)
    {
      // Original settled Yes/No artwork follows the current pointer hit,
      // not retained keyboard focus. Keep Cancel focus and modal containment.
      ConfirmBtn.TextureFocused = null;
      CancelBtn.TextureFocused = null;
    }
    VisibilityChanged += () =>
    {
      if (IsVisibleInTree()) return;
      confirmAction = null;
      requestId++;
      trialFocus.End();
    };
    ConfirmBtn.ButtonDown += OnConfirmBtnDown;
    CancelBtn.ButtonDown += OnCancelBtnDown;
    GuiInput += DismissFailure;
    TipMessage.GuiInput += DismissFailure;
    // Scene placeholders are upstream translations, never runtime UI content.
    ConfirmLabel.Text="";TipLabel.Text="";
  }
  public override void _ExitTree()
  {
    confirmAction = null;
    requestId++;
    trialFocus.End();
  }
  public void Open(string text1, string text2, bool confirm, Action action)
  {
    ulong opened = ++requestId;
    failureVisible=false;
    SetMessage(ConfirmLabel,ref originalConfirm,text1,false);
    SetMessage(TipLabel,ref originalTip,text2,true);
    ConfirmMessage.Visible = confirm;
    TipMessage.Visible = !confirm;
    confirmAction = confirm ? action : null;
    Show();
    trialFocus.Begin(this);
    if (!confirm) action();
    if (OwnsRequest(opened)) trialFocus.Focus();
  }

  private bool OwnsModal() => _engine.UiMgr.UiQueue.TryPeek(out var top) && top == this;
  internal ulong RequestId => requestId;
  internal bool OwnsRequest(ulong id) => requestId == id && IsVisibleInTree() && OwnsModal();

  public void OnConfirmBtnDown()
  {
    ulong current = requestId;
    if (!OwnsRequest(current) || !ConfirmMessage.IsVisibleInTree() || confirmAction == null) return;
    Action action = confirmAction;
    confirmAction = null;
    action();
    // Synchronous actions can close the dialog, open a successor, or show a
    // failure in this same control. Only update the dialog we just consumed.
    if (!OwnsRequest(current) || failureVisible) return;
    TipMessage.Visible = TipLabel.Text != "";
    ConfirmMessage.Hide();
    trialFocus.Focus();
  }
  public void OnCancelBtnDown()
  {
    if (confirmAction != null && ConfirmMessage.IsVisibleInTree()) Close();
  }
  public void ShowFailure(string text)
  {
    if (!OwnsModal())
    {
      if (_engine.UiMgr.UiQueue.Contains(this)) return;
      _engine.UiMgr.UiQueue.Push(this);
    }
    confirmAction = null;
    requestId++;
    if(!IsVisibleInTree()){Show();trialFocus.Begin(this);}
    failureVisible=true;
    SetMessage(TipLabel,ref originalTip,text,true);
    ConfirmMessage.Hide();TipMessage.Show();Show();
    trialFocus.Focus();
  }
  private void DismissFailure(InputEvent input)
  {
    if(failureVisible && ((input is InputEventKey key && key.Pressed && !key.Echo &&
        key.Keycode is Key.Enter or Key.KpEnter or Key.Escape or Key.Space) ||
        (input is InputEventMouseButton mouse && mouse.Pressed)))
    {AcceptEvent();Close();}
  }
  public void Close()
  {
    if (!OwnsRequest(requestId)) return;
    failureVisible=false;
    confirmAction = null;
    requestId++;
    ConfirmMessage.Hide();
    TipMessage.Hide();
    if (OwnsModal()) _engine.UiMgr.ReturnScene();
  }

  private static void SetMessage(Label template,ref Node2D drawing,string text,bool tip)
  {
    if(drawing!=null){drawing.Free();drawing=null;}
    bool original=OriginalUiText.TryDescribe(text,out string plain);
    template.Text=plain;
    template.Visible=!original;
    if(!original)return;
    // F20 original bitmap font. Preserved original load/overwrite captures
    // show unoutlined text and 28-pixel line pitch (see UI research report).
    string[] lines=plain.Split('\n');
    int width=0;foreach(string line in lines)width=Math.Max(width,line.Length*20);
    var parent=template.GetParent<Control>();
    drawing=new Node2D {Name=tip?"OriginalTipText":"OriginalConfirmText"};
    parent.AddChild(drawing);
    // Both measured confirmation literals begin at x=520 on the 1280-wide
    // original client, even when their first-line lengths differ.
    drawing.Position=new Vector2(tip?(parent.Size.X-width)/2:parent.Size.X/2-120,
        tip?(parent.Size.Y-28)/2:parent.Size.Y/2-52);
    for(int i=0;i<lines.Length;i++) {
      // FontSize stays at the normal 28-point baseline so the independently
      // measured F20 glyph submission path applies. Explicit line placement
      // preserves literal LF; the scenario parser otherwise ignores raw LF.
      // Authenticated SaveDone/LoadDone use the measured descriptor49 crop34.
      // Keep other tip policy separate; ordinary pixels/timing remain unverified.
      var line=new Wa2Label {Name="Line"+i,MaxChars=64,Shadow=false,
        BodySourceSize=tip && !OriginalUiText.IsCompletion(text) ? 32 : 34,Position=new Vector2(0,i*28)};
      drawing.AddChild(line);line.SetText("<F20"+lines[i]+">");
    }
  }
}
