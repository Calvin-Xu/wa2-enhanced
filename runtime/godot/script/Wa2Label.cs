// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified: measured text adapters; single-byte layout repair. See UPSTREAM.json.
// using FFmpeg.AutoGen;
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
public class TextParseResult
{
	public Vector2 EndPosition = Vector2.Zero;
	public bool ParseEnd = false;
	public bool WaitKey = false;
}
public class TextTag
{
	public int Type;
	public int Value;
}
public class CharRenderData
{
    public bool Ruby;
	public int X;
	public int Y;
	public int Size;
	public float Alpha = 1.0f;
	public char Chr;
    public JapaneseTextUnit SourceUnit;
    public int? UnicodeCodepoint => SourceUnit != null ? SourceUnit.UnicodeCodepoint : (int)Chr;
    public int AtlasIndex => SourceUnit != null ? SourceUnit.AtlasIndex :
        Wa2Def.FontMap.TryGetValue(Chr,out var value) ? value : -1;
	public CharRenderData(char ch, int drawX, int drawY, int size, int v)
	{
		X = drawX;
		Y = drawY;
		Chr = ch;
		Size = size;
        // Original submission alpha: clamp distance to 0..16, scale to
        // the supplied 255 opacity, truncate, then normalize for Godot.
        Alpha = (Math.Clamp(v, 0, 16) * 255 / 16) / 255.0f;
	}
}
[GlobalClass]
public partial class Wa2Label : Node2D
{
	[Export]
	public Color Color = new Color(1.0f, 1.0f, 1.0f, 1.0f);
	[Export]
	public string Text { get => semanticText; set { semanticText=value??"";textSource=null;ResetPresentation(); } }
    private string semanticText="";
	[Export]
	public Texture2D FontTexture;
	[Export]
	public Texture2D ShadowTexture;
	[Export]
	public bool Shadow = true;
	[Export]
	public int FontSize = 28;
	// A descriptor's atlas scale denominator is distinct from the initial
	// glyph size. Zero preserves unmeasured legacy UI labels; explicit values
	// enable the original descriptor contract (see FIDELITY_DESCRIPTORS_RUBY).
	[Export]
	public int DescriptorFontSize = 0;
	private bool MeasuredFontLayout => FontSize == 28 || DescriptorFontSize > 0;
	private int DescriptorMetric => DescriptorFontSize > 0 ? DescriptorFontSize : FontSize;
	[Export]
	public int Rect1Size = 40;
	[Export]
	public int BodySourceSize = 32;
	// Original parser origin participates in integer endpoint rounding before
	// the separate scene transform. Keep it distinct from Node2D.Position.
	[Export]
	public Vector2I ParserOrigin = Vector2I.Zero;
	// [Export]
	// public int Rect2Size = 31;
	[Export]
	public int ParagraphSpacing = 13;
	[Export]
	public int LineSpacing = 0;
	[Export]
	public int MaxLines = 4;
	[Export]
	public int MaxChars = 28;
	// [Export]
	// public string EllipsisChar = "…";
	[Export]
	// Preserve the previous effective tint until original UI color binding is
	// measured. Explicit descriptor colors now reach the measured draw paths.
	public Color ShadowColor = new Color(0.15f, 0.15f, 0.15f, 1.0f);
														 // [Export]
														 // public int ShadowSize = 8; // 阴影大小

	public int Segment = 0;
	public int ProgressStep = 0;
	private List<CharRenderData> _renderDatas = new();
	public override void _Ready()
    {
        trialRubyBody = ResourceLoader.Load<Texture2D>("res://assets/fonts/jp/14pt本体.wa2tex");
        trialRubyShadow = ResourceLoader.Load<Texture2D>("res://assets/fonts/jp/14pt袋.wa2tex");
		if (Wa2EngineMain.Engine.Lang == Wa2EngineMain.Language.JP)
		{

			FontTexture = ResourceLoader.Load<Texture2D>("res://assets/fonts/jp/本体80.wa2tex");
			ShadowTexture = ResourceLoader.Load<Texture2D>("res://assets/fonts/jp/袋影80.wa2tex");
		}
		else
		{
			FontTexture = ResourceLoader.Load<Texture2D>("res://assets/fonts/cn/本体80.wa2tex");
			ShadowTexture = ResourceLoader.Load<Texture2D>("res://assets/fonts/cn/袋影80.wa2tex");
		}
	}

	public override void _Draw()
	{
        BeginVectorDraw();
		foreach (CharRenderData r in _renderDatas)
		{
			DrawChar(r);
		}
        EndVectorDraw();
		PublishPresentation();
	}
	// public override void _PhysicsProcess(double delta)
	// {

	// }
	public void Clear()
	{
		_renderDatas.Clear();
		ResetPresentation();
	}
    private readonly record struct WaitingLayout(ulong Revision, int Segment, int FontSize,
        int DescriptorSize, int CellSize, int BodySize, Vector2I Origin, int ParagraphSpacing,
        int LineSpacing, int MaxLines, int MaxChars, Color Colour, Color ShadowColour,
        bool Shadow, Texture2D FontTexture, Texture2D ShadowTexture, bool OriginalBitmap,
        Wa2EngineMain.Language Language);
    private WaitingLayout waitingLayout;
    private TextParseResult waitingResult;
    public TextParseResult UpdateWaiting()
    {
        var layout = new WaitingLayout(presentationRevision, Segment, FontSize, DescriptorFontSize,
            Rect1Size, BodySourceSize, ParserOrigin, ParagraphSpacing, LineSpacing, MaxLines, MaxChars,
            Color, ShadowColor, Shadow, FontTexture, ShadowTexture, PreferOriginalBitmap,
            Wa2EngineMain.Engine?.Lang ?? Wa2EngineMain.Language.JP);
        if (waitingResult != null && waitingLayout == layout) return waitingResult;
        var result = Update(0);
        waitingLayout = layout; waitingResult = result;
        return result;
    }
	public TextParseResult Update(int progress)
	{
        waitingResult = null; // Any explicit parse supersedes the cached waiting layout.
		PrepareTextSource();
		//遍历所有字符
		_renderDatas.Clear();
		int Speed = 10;
		int curprogress = 0; // WA2: accumulated tenths; truncate only when queried
		int waitprogress = 0;
		int curSegment = 0;
		int modFontSize = FontSize;
		Stack<TextTag> tagList = new();
		int drawX = 0;
		int drawY = 0;
		int lastDrawX = 0;
		TextParseResult r = new();
		bool heightClipped = false;
		bool wrapHold = false;
		bool alreadyHanging = false;
		// int drawX = 0;
		// int drawY = 0;
		for (int i = 0; i < layoutText.Length; i++)
		{
			//当前进度超过目标进度时
			if (r.WaitKey)
			{
				break;
			}
			if (waitprogress > 0)
			{
				if (curSegment >= Segment) curprogress += waitprogress * 10;
				waitprogress = 0;
			}
			if (curprogress / 10 >= progress && progress != -1)
			{
				if (curSegment >= Segment)
				{
					// r.ParseEnd = true;

					break;
				}
			}

			switch (layoutText[i])
			{
				case (char)0:
					break;
				case (char)0xa:
					break;
				case '<':
					if (tagList.Count < 15)
					{
						TextTag tag = new();
						switch (layoutText[++i])
						{
							case 'A':
							case 'a':
								tag.Type = 6;
								tagList.Push(tag);
								break;
							case 'B':
							case 'b':
								tag.Type = 2;
								tagList.Push(tag);
								break;
							case 'C':
							case 'c':
								tag.Type = 1;
								tagList.Push(tag);
								break;
							case 'D':
							case 'd':
								tag.Type = 0;
								tagList.Push(tag);
								break;
							case 'E':
							case 'G':
							case 'H':
							case 'I':
							case 'J':
							case 'L':
							case 'M':
							case 'N':
							case 'O':
							case 'P':
							case 'Q':
							case 'T':
							case 'U':
							case 'V':
							case 'X':
							case 'Y':
							case 'Z':
							case '[':
							case '\\':
							case ']':
							case '^':
							case '_':
							case '`':
							case 'e':
							case 'g':
							case 'h':
							case 'i':
							case 'j':
							case 'l':
							case 'm':
							case 'n':
							case 'o':
							case 'p':
							case 'q':
							case 't':
							case 'u':
							case 'v':
								break;
							case 'F':
							case 'f':
								tag.Type = 4;
								tag.Value = TrialBodyGlyphsEnabled ? modFontSize : FontSize;
								i++;
								modFontSize = ParseDecimalDigits(layoutText, ref i);
								tagList.Push(tag);
								break;
							case 'K':
							case 'k':
								tag.Type = 3;
								tagList.Push(tag);
								break;
							case 'R':
							case 'r':
								//记录当前绘制的位置方便下次遇到|符号时绘制注音字符
								tag.Type = 5;
								tag.Value = drawX;
								tagList.Push(tag);
								break;
							case 'S':
							case 's':
								tag.Type = 7;
								tag.Value = Speed;
								i++;
								switch (ParseDecimalDigits(layoutText, ref i))
								{
									case 0:
										Speed = 100;
										break;
									case 1:
										Speed = 80;
										break;
									case 2:
										Speed = 60;
										break;
									case 3:
										Speed = 40;
										break;
									case 4:
										Speed = 20;
										break;
									case 5:
										Speed = 10;
										break;
									case 6:
										Speed = 6;
										break;
									case 7:
										Speed = 4;
										break;
									case 8:
										Speed = 2;
										break;
									case 9:
										Speed = 1;
										break;
									case 10:
										Speed = 0;
										break;
								}
								tagList.Push(tag);
								break;
							case 'W':
							case 'w':
								tag.Type = 8;
								i++;
								waitprogress = ParseDecimalDigits(layoutText, ref i);
								tagList.Push(tag);
								break;
						}
					}
					break;
				case '>':
					if (tagList.Count > 0)
					{
						TextTag tag = tagList.Pop();
						switch (tag.Type)
						{
							case 1:
							case 2:
								break;
							case 3:
								break;
							case 5:
								// Both original parsers defer automatic line wrapping
								// while the ruby parent is the active tag. Its annotation
								// belongs to that row, even past the ordinary box edge.
								if (MeasuredFontLayout && drawX >= MaxChars * (DescriptorMetric + LineSpacing) - modFontSize - LineSpacing + 1)
								{
									lastDrawX = drawX - modFontSize;
									drawY += DescriptorMetric + ParagraphSpacing;
									drawX = 0;
									wrapHold = true;
									alreadyHanging = false;
								}
								break;
							case 4:
								modFontSize = tag.Value;
								break;
							case 6:
								break;
							case 7:
								Speed = tag.Value;
								break;
						}
					}
					break;
				case '\\':
					switch (layoutText[++i])
					{
						case '<':
						case '>':
						case '\\':
						case '^':
						case '|':
						case '~':
							break;
						case '=':
						case '?':
						case '@':
						case 'A':
						case 'B':
						case 'C':
						case 'D':
						case 'E':
						case 'F':
						case 'G':
						case 'H':
						case 'I':
						case 'J':
						case 'K':
						case 'L':
						case 'M':
						case 'N':
						case 'O':
						case 'P':
						case 'Q':
						case 'R':
						case 'S':
						case 'T':
						case 'U':
						case 'V':
						case 'W':
						case 'X':
						case 'Y':
						case 'Z':
						case '[':
						case ']':
						case '_':
						case '`':
						case 'a':
						case 'b':
						case 'c':
						case 'd':
						case 'e':
						case 'f':
						case 'g':
						case 'h':
						case 'i':
						case 'j':
						case 'l':
						case 'm':
						case 'o':
						case 'p':
						case 'q':
						case 'r':
						case 's':
						case 't':
						case 'u':
						case 'v':
						case 'w':
						case 'x':
						case 'y':
						case 'z':
						case '{':
						case '}':
							break;
						case 'k':
							if (curSegment >= Segment && Segment != -1)
							{
								// if (progress != -1)
								// {
								r.WaitKey = true;
								// }

								// break;
								// r.ParseEnd = true;
							}
							curSegment++;
							break;
						case 'n':
							lastDrawX = drawX;
							// An explicit newline after automatic wrapping consumes
							// that wrap once. Leading and consecutive newlines still
							// create blank rows in both measured original parsers.
							if (MeasuredFontLayout ? !wrapHold : drawX > 0)
							{
								drawY += DescriptorMetric + ParagraphSpacing;
								drawX = 0;
							}
							wrapHold = false;
							alreadyHanging = false;

							break;
					}
					break;
				case '^':
					break;
				case '`':
					break;
				case '|':
					//标签类型为5时绘制注音字符
					if (tagList.Count > 0 && tagList.Peek().Type == 5)
					{
						if (TrialAppendRuby(tagList.Peek().Value, drawX, drawY, modFontSize,
                            progress < 0 || curSegment < Segment ? 16 : progress - curprogress / 10, ref i)) break;
                        int x = tagList.Peek().Value;
						int y = drawY - 13;
						i++;
						while (layoutText[i] != '>')
						{

							if (curSegment >= Segment)
							{
								_renderDatas.Add(SourceGlyph(i, x + (FontSize - FontSize / 2) / 2, y, FontSize / 2, progress - curprogress / 10));

							}
							else
							{
								_renderDatas.Add(SourceGlyph(i, x + (FontSize - FontSize / 2) / 2, y, FontSize / 2, 16));
							}
							x += FontSize + LineSpacing;
							i++;
						}
					}
					break;
				case '~':
					break;
				default:
					if (curSegment >= Segment)
					{
						curprogress += Speed;
						int v = 16;
						if (progress >= 0)
						{
							v = progress - (curprogress - Speed) / 10; // truncate accumulated pre-glyph tenths
						}
						_renderDatas.Add(SourceGlyph(i, drawX, drawY, modFontSize, v));
					}
					else
					{
						_renderDatas.Add(SourceGlyph(i, drawX, drawY, modFontSize, 16));
					}
					lastDrawX = drawX;
					wrapHold = false;
					if (drawX >= ((MaxChars - 1) * (DescriptorMetric + LineSpacing)) &&
						!(MeasuredFontLayout && tagList.Count > 0 && tagList.Peek().Type == 5) &&
						!(MeasuredFontLayout && FollowingGlyphHangs(i, ref alreadyHanging)))
					{
						drawY += DescriptorMetric + ParagraphSpacing;
						drawX = 0;
						wrapHold = true;
						alreadyHanging = false;
					}
					else
					{
						// Both original parsers halve the combined size/spacing for
						// these single-byte glyphs. Other kana byte forms are still
						// an explicit mapping gap in the fidelity matrix.
						drawX += MeasuredFontLayout && (textSource!=null?textSource[i].HalfWidth:TrialIsHalfWidth(layoutText[i]))
							? (modFontSize + LineSpacing) / 2
							: modFontSize + LineSpacing;
					}
					break;
			}
			// Measured original descriptor height limit. Numeric size tags can
			// exhaust a one-line box before submitting the next glyph.
			if (MeasuredFontLayout && drawY >= MaxLines * (DescriptorMetric + ParagraphSpacing) - modFontSize - ParagraphSpacing + 1)
			{
				heightClipped = true;
				break;
			}
		}

		if (drawX != 0 || drawY == 0 || drawX > (MaxChars + 1) * (FontSize + LineSpacing))
		{
			r.EndPosition = new Vector2(drawX, drawY);

		}
		else
		{
			r.EndPosition = new Vector2(lastDrawX + FontSize, drawY - FontSize - ParagraphSpacing);

		}

		r.ParseEnd = heightClipped || (progress < 0 ? !r.WaitKey : curprogress / 10 <= (progress - 16));
		StagePresentation(r);
		QueueRedraw();
		return r;
	}
	public int ParseDecimalDigits(string input, ref int index)
	{
		int result = 0;

		while (index < input.Length && char.IsDigit(input[index]))
		{
			result = result * 10 + (input[index] - '0');
			index++;
		}
		if (index >= input.Length || input[index] != ':')
			index = Math.Max(0, index - 1);

		return result;
	}
	public void DrawChar(CharRenderData r)
	{

		if (r.AtlasIndex < 0)
		{
			GD.Print($"未知字符 '{r.Chr}'");
			return;
		}
		int pos = r.AtlasIndex;
        if (r.Ruby && pos >= 0) { TrialDrawRuby(r, pos); return; }
		if (pos >= 0)
		{
			if (TrialDrawMeasuredBody(r, pos)) return;
            int x = pos % 80;
			int y = pos / 80;
			Rect2 rect = new(new Vector2(r.X, r.Y), new Vector2(r.Size, r.Size));
			Rect2 rect2 = new(new Vector2(r.X - r.Size / 28f * 2, r.Y - r.Size / 28f * 2), new Vector2(r.Size / 28f * 32, r.Size / 28f * 32));
			Rect2 srcRect = new(new Vector2(x, y) * Rect1Size + new Vector2(4, 4), new Vector2(28, 28));
			Rect2 shadowRect = new(new Vector2(x, y) * Rect1Size + new Vector2(2, 2), new Vector2(32, 32));
			if (Shadow)
			{
				TrialSubmitBodyRect(ShadowTexture, rect2, shadowRect, new Color(0.15f, 0.15f, 0.15f, r.Alpha), true, r);
				TrialSubmitBodyRect(FontTexture, rect, srcRect, new Color(Color.R, Color.G, Color.B, r.Alpha), false, r);
			}
			else
			{
				TrialSubmitBodyRect(FontTexture, rect, srcRect, new Color(Color.R, Color.G, Color.B, r.Alpha), false, r);
			}



		}
	}
	public TextParseResult SetText(string text, int progress = -1)
	{
		Text = text;
		return Update(progress);
	}
}
