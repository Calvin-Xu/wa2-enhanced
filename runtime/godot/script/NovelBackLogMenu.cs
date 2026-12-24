// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified to match the observed original novel backlog width.
using Godot;
using System;
using System.Collections.Generic;

public partial class NovelBackLogMenu : BasePage
{
	[Export]
	public VScrollBar ScrollBar;
	[Export]
	public Wa2Label TextLabel;
	private Control _pixelClip;
	private readonly List<Wa2Label> _visibleLabels = new();
	private readonly List<int> _boundEntries = new();
	private readonly List<double> _entryTops = new();
	private readonly List<double> _entryHeights = new();
	private bool _pixelScroll;
	private bool _configuringScroll;
	private double _contentPixels;
	private double _originalStep, _originalPage;
	private float _originalCustomStep;
	private bool _originalRounded;
	private const double EdgePadding = 16;
	public override void _Ready()
	{
		base._Ready();
		TextLabel.MaxChars = 40;
		if (_engine.Lang == Wa2EngineMain.Language.JP)
		{
			// Matched original Japanese novel history: 28-pixel font, 42-pixel rows.
			TextLabel.Position = new Vector2(TextLabel.Position.X, 44);
			TextLabel.ParagraphSpacing = 14;
		}
		Modulate = new Color(1, 1, 1, 1);
		Scale = new Vector2(1, 1);
		BackLogMenu.ConfigureScrollGrabberStyles(ScrollBar);
		_originalStep = ScrollBar.Step;
		_originalPage = ScrollBar.Page;
		_originalCustomStep = ScrollBar.CustomStep;
		_originalRounded = ScrollBar.Rounded;
		ScrollBar.ValueChanged += OnScrollBarValChanged;
		EnhancedRuntime.Changed += OnEnhancedChanged;
	}
	public override void _ExitTree() => EnhancedRuntime.Changed -= OnEnhancedChanged;
	private void EnsurePixelLabels()
	{
		if (_pixelClip != null) return;
		Vector2 origin = TextLabel.Position;
		_pixelClip = new Control { Name = "EnhancedNovelHistoryClip",
			Position = new Vector2(origin.X, origin.Y - (float)EdgePadding),
			Size = new Vector2(Math.Max(1, ScrollBar.Position.X - origin.X - 8),
				Math.Max(1, ScrollBar.Position.Y + ScrollBar.Size.Y - origin.Y + (float)EdgePadding)),
			MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
		AddChild(_pixelClip);
		TextLabel.Reparent(_pixelClip, false);
		TextLabel.Position = new Vector2(0, (float)EdgePadding);
		_visibleLabels.Add(TextLabel);
		_boundEntries.Add(-1);
	}
	private TextParseResult BindLabel(Wa2Label label, int index)
	{
		var entry = _engine.Backlogs[index];
		EnhancedLookup.Register(label); label.EnhancedLookupEntry = entry;
		label.Segment = entry.Segment;
		// Keep the original label's encoded Japanese/ruby source, font metrics
		// and descriptor parser. Only the scroll presentation is enhanced.
		label.AssignTextValue(entry.Text, entry.TextSource);
		return label.Update(-1);
	}
	private void MeasureEntries()
	{
		_entryTops.Clear(); _entryHeights.Clear();
		double y = EdgePadding;
		double line = Math.Max(1, TextLabel.FontSize + TextLabel.ParagraphSpacing);
		for (int i = 0; i < _engine.Backlogs.Count; i++)
		{
			TextParseResult result = BindLabel(TextLabel, i);
			double height = Math.Max(line, result.EndPosition.Y + line) + EdgePadding;
			_entryTops.Add(y); _entryHeights.Add(height);
			y += height;
		}
		_contentPixels = y;
		for (int i = 0; i < _boundEntries.Count; i++) _boundEntries[i] = -1;
	}
	private double MaximumPixelOffset() => Math.Max(0, _contentPixels - _pixelClip.Size.Y);
	private int EntryAt(double offset)
	{
		// Prefix positions are monotone. History can contain thousands of
		// entries; scrolling searches the positions without reparsing them.
		int lo = 0, hi = _entryTops.Count;
		while (lo < hi)
		{
			int middle = lo + (hi - lo) / 2;
			if (_entryTops[middle] + _entryHeights[middle] <= offset) lo = middle + 1;
			else hi = middle;
		}
		return lo;
	}
	private void PositionPixelLabels(double offset)
	{
		int first = EntryAt(offset);
		int slot = 0;
		for (int index = first; index < _entryTops.Count && _entryTops[index] < offset + _pixelClip.Size.Y; index++, slot++)
		{
			if (slot == _visibleLabels.Count)
			{
				var label = (Wa2Label)TextLabel.Duplicate((int)Node.DuplicateFlags.Scripts);
				label.Name = "EnhancedNovelHistoryLabel" + slot;
				_pixelClip.AddChild(label);
				_visibleLabels.Add(label); _boundEntries.Add(-1);
			}
			Wa2Label current = _visibleLabels[slot];
			if (_boundEntries[slot] != index)
			{
				BindLabel(current, index);
				_boundEntries[slot] = index;
			}
			current.Position = new Vector2(0, (float)(_entryTops[index] - offset));
			current.Show();
		}
		for (; slot < _visibleLabels.Count; slot++) _visibleLabels[slot].Hide();
	}
	private void ConfigureScrollMode(bool newest)
	{
		_configuringScroll = true;
		int oldEntry = _pixelScroll ? Math.Min(EntryAt(ScrollBar.Value), Math.Max(0, _entryTops.Count - 1))
			: (int)ScrollBar.Value;
		_pixelScroll = EnhancedRuntime.Enabled;
		if (_pixelScroll) { EnsurePixelLabels(); MeasureEntries(); }
		if (_pixelClip != null) _pixelClip.ClipContents = _pixelScroll;
		ScrollBar.Step = _pixelScroll ? 0 : _originalStep;
		ScrollBar.Rounded = _pixelScroll ? false : _originalRounded;
		ScrollBar.CustomStep = _pixelScroll ? 42 : _originalCustomStep;
		ScrollBar.MaxValue = _pixelScroll ? Math.Max(_pixelClip.Size.Y, _contentPixels)
			: Math.Max(0, _engine.Backlogs.Count - 1);
		ScrollBar.Page = _pixelScroll ? _pixelClip.Size.Y : _originalPage;
		double maximum = _pixelScroll ? MaximumPixelOffset() : ScrollBar.MaxValue;
		double wanted = _pixelScroll && _entryTops.Count > 0 ? _entryTops[Math.Min(oldEntry, _entryTops.Count - 1)] : oldEntry;
		ScrollBar.SetValueNoSignal(newest ? maximum : Math.Clamp(wanted, 0, maximum));
		if (!_pixelScroll && _pixelClip != null)
		{
			for (int i = 1; i < _visibleLabels.Count; i++) _visibleLabels[i].Hide();
			TextLabel.Position = new Vector2(0, (float)EdgePadding);
			TextLabel.Show();
		}
		_configuringScroll = false;
		OnScrollBarValChanged(ScrollBar.Value);
	}
	private void OnEnhancedChanged()
	{
		if (_pixelScroll != EnhancedRuntime.Enabled && _engine != null && IsVisibleInTree() && _engine.UiMgr.UiQueue.Count > 0 &&
			_engine.UiMgr.UiQueue.Peek() == this) ConfigureScrollMode(false);
	}
	public override void _Input(InputEvent @event)
	{
        if (EnhancedLookup.InputBlocked(GetWindow())) return;
		if (_engine == null || !IsVisibleInTree() ||
			_engine.State != Wa2EngineMain.GameState.GAME ||
			_engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != this ||
			!BacklogScrollInput.OwnsWindow(@event, GetWindow())) return;
		if (_pixelScroll)
		{
			if (@event is InputEventKey navigation && navigation.Pressed && !navigation.Echo)
			{
				if (navigation.Keycode is Key.Backspace or Key.Escape)
				{ GetViewport().SetInputAsHandled(); Close(); return; }
				if (navigation.Keycode is Key.Home or Key.End)
				{
					GetViewport().SetInputAsHandled();
					ScrollBar.Value = navigation.Keycode == Key.Home ? 0 : MaximumPixelOffset();
					return;
				}
			}
			if (!BacklogScrollInput.TryMovement(@event, _pixelClip.Size.Y, out double movement)) return;
			GetViewport().SetInputAsHandled();
			ScrollBar.Value = Math.Clamp(ScrollBar.Value + movement, 0, MaximumPixelOffset());
			return;
		}
		int direction = 0;
		bool cancel = false;
		if (@event is InputEventMouseButton mouse && mouse.Pressed)
			direction = mouse.ButtonIndex switch {
				MouseButton.WheelUp => -1,
				MouseButton.WheelDown => 1,
				_ => 0
			};
		else if (@event is InputEventKey key && key.Pressed && !key.Echo)
		{
			cancel = key.Keycode == Key.Backspace;
			direction = key.Keycode switch {
				Key.Pageup => -1,
				Key.Pagedown => 1,
				_ => 0
			};
		}
		if (!cancel && direction == 0) return;
		// Original Base handler 0x410430 uses the same one-step navigation for
		// novel history, with a single-message Count-1 limit. Our newest entry
		// is MaxValue; actual Special/Wine wheel cadence remains a comparison.
		// Consume before mutation or Close so the scrollbar cannot double-scroll
		// and the dialogue revealed on closing cannot receive this same input.
		GetViewport().SetInputAsHandled();
		if (cancel || (direction > 0 && ScrollBar.Value >= ScrollBar.MaxValue))
			Close();
		else
			ScrollBar.Value = Math.Clamp(ScrollBar.Value + direction, ScrollBar.MinValue, ScrollBar.MaxValue);
	}
	public override void Open()
	{
		Show();
		BgmPlayer.Show();
		_engine.AdvMain.Hide();
		ConfigureScrollMode(true);
	}
	public override void Close()
	{
		Hide();
		BgmPlayer.Hide();
		_engine.UiMgr.ReturnScene();
		_engine.AdvMain.Show();
	}


	public void OnScrollBarValChanged(double val)
	{
		if (_configuringScroll) return;
		if (_pixelScroll)
		{
			if (_pixelClip != null) PositionPixelLabels(Math.Clamp(val, 0, MaximumPixelOffset()));
			return;
		}
		if (_engine.Backlogs.Count == 0) { TextLabel.Clear(); TextLabel.QueueRedraw(); return; }
		int pos = (int)val;
		EnhancedLookup.Register(TextLabel); TextLabel.EnhancedLookupEntry = _engine.Backlogs[pos];
		TextLabel.Segment = _engine.Backlogs[pos].Segment;
		TextLabel.SetText(_engine.Backlogs[pos].Text);

	}
}
