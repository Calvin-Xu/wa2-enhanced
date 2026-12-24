// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for measured Special slot captions; see ../UPSTREAM.json and ../NOTICE.
using Godot;
using System;
using System.Buffers.Binary;
using System.Text;
public partial class DataSlot : Wa2Button
{
  [Export]
  public TextureRect NoData;
  [Export]
  public TextureRect ExistData;
  [Export]
  public TextureRect SaveTexture;
  [Export]
  public Label IdxLabel;
  [Export]
  public Label DateLabel;
  [Export]
  public TextureRect Category;
  [Export]
  public Label DayLabel;
  [Export]
  public TextureRect Month;
  [Export]
  public Wa2Label FirstSentenceLabel;
  private OriginalQuickDate _originalDate;
  private OriginalSaveSlotNumber _originalNumber;

  private void ShowSlotNumber(int number)
  {
    IdxLabel.Text = number.ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
    if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") is not ("base" or "special") ||
        Wa2EngineMain.Engine.Lang != Wa2EngineMain.Language.JP)
    {
      _originalNumber?.Hide();
      IdxLabel.Show();
      return;
    }
    try
    {
      if (_originalNumber == null)
      {
        // Both original card constructors use absolute (20+632*column,
        // 132+96*row), relative to card origin (8+632*column,112+96*row).
        _originalNumber = new OriginalSaveSlotNumber { Name = "OriginalSlotNumber",
          Position = new Vector2(12, 20), Visible = false };
        AddChild(_originalNumber);
      }
      _originalNumber.SetNumber(number);
      IdxLabel.Hide();
      _originalNumber.Show();
    }
    catch (Exception)
    {
      // Presentation failure must not clear a valid card or disable Save/Load.
      _originalNumber?.Hide();
      IdxLabel.Show();
    }
  }

  private void ShowSavedDate(int year, int month, int day, int hour, int minute)
  {
    if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") is not ("base" or "special") ||
        Wa2EngineMain.Engine.Lang != Wa2EngineMain.Language.JP)
    {
      _originalDate?.Hide();
      DateLabel.Show();
      return;
    }
    DateLabel.Hide();
    // Display-only: an invalid date or missing atlas must not clear a valid
    // numbered card, change its file cursor, or disable its backend action.
    try
    {
      var saved = new DateTime(year, month, day, hour, minute, 0);
      if (_originalDate == null)
      {
        _originalDate = new OriginalQuickDate { Name = "OriginalSavedDate",
          Position = new Vector2(192, 20), Visible = false };
        AddChild(_originalDate);
      }
      _originalDate.SetDate(saved, zeroPadYear: true);
      _originalDate.Show();
    }
    catch (Exception)
    {
      _originalDate?.Hide();
    }
  }

  public void Update(int idx)
  {
    ShowSlotNumber(idx + 1);
    string path = Wa2EngineMain.Engine.SavPath + string.Format("sav{0:D2}.sav", idx);
    using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
    byte[] prefix = SceneSaveReader.ReadPreview(file);
    if (prefix == null || !SceneSaveReader.TryPreviewDate(prefix, out DateTime saved))
    {
      Clear();
      return;
    }
    int scriptOffset = SceneSaveReader.TimestampBytes + SceneSaveReader.ThumbnailBytes;
    string scriptName = prefix.AsSpan(scriptOffset, 8).ToArray().GetStringFromUtf8().Replace("\0", "");
    if (string.IsNullOrEmpty(scriptName)) { Clear(); return; }
    DateLabel.Text = saved.ToString("yyyy MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    byte[] pixels = prefix.AsSpan(SceneSaveReader.TimestampBytes, SceneSaveReader.ThumbnailBytes).ToArray();
    using var previewImage = Image.CreateFromData(256, 144, false, Image.Format.Rgb8, pixels);
    SaveTexture.Texture = EnhancedArtwork.PreparePreview(previewImage, ImageTexture.CreateFromImage(previewImage));
    Category.Show();
    AtlasTexture texture = (AtlasTexture)Category.Texture;
    if (NativePlayerMode.Enabled && OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special")
    {
      int row = NativeSaveCaption.SpecialRow(scriptName);
      if (row < 0) Category.Hide(); // Do not substitute an unrelated chapter label.
      else
      {
        if (texture.Atlas.GetSize() != new Vector2(248, 888))
          throw new System.IO.InvalidDataException("Unrecognized Special save caption atlas");
        texture.Region = new Rect2(0, row * 24, 248, 24);
      }
    }
    else if (scriptName[0] == '1')
    {
      texture.Region = new Rect2(0, 0, 248, 24);
    }
    else if (scriptName[0] == '2')
    {
      texture.Region = new Rect2(0, 24, 248, 24);
    }
    else if (scriptName[0] == '3')
    {
      texture.Region = new Rect2(0, 48, 248, 24);
    }
    else if (scriptName == "5000")
    {
      texture.Region = new Rect2(0, 144, 248, 24);
    }
    else if (scriptName == "5001")
    {
      texture.Region = new Rect2(0, 168, 248, 24);
    }
    else if (scriptName == "5002")
    {
      texture.Region = new Rect2(0, 192, 248, 24);
    }
    else if (scriptName == "5003")
    {
      texture.Region = new Rect2(0, 216, 248, 24);
    }
    else if (scriptName == "5004")
    {
      texture.Region = new Rect2(0, 240, 248, 24);
    }
    else if (scriptName == "5100")
    {
      texture.Region = new Rect2(0, 264, 248, 24);
    }
    else if (scriptName == "5101")
    {
      texture.Region = new Rect2(0, 288, 248, 24);
    }
    else if (scriptName == "5102")
    {
      texture.Region = new Rect2(0, 312, 248, 24);
    }
    else if (scriptName == "5103")
    {
      texture.Region = new Rect2(0, 336, 248, 24);
    }
    else if (scriptName == "5104")
    {
      texture.Region = new Rect2(0, 360, 248, 24);
    }
    else Category.Hide();

    int month = BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(scriptOffset + 12, 4));
    int day = BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(scriptOffset + 16, 4));
    if (scriptName[0] is '2' or '3' && month is >= 1 and <= 12 && day is >= 1 and <= 31)
    {
      Month.Show();
      DayLabel.Show();

      AtlasTexture texture2 = (AtlasTexture)Month.Texture;
      int m = month - 1;
      texture2.Region = new Rect2(m / 4 * 40, m % 4 * 24, 40, 24);
      DayLabel.Text = string.Format("{0:D2}", day);
    }
    else
    {
      Month.Hide();
      DayLabel.Hide();
    }
    string text = Encoding.Unicode.GetString(prefix.AsSpan(SceneSaveReader.PreviewBytes - 1024)).Replace("\n", "").Replace("\\n", "").Replace("\0", "");
    if (text.Length >= 14)
    {
      text = text.Substring(0, 13) + "…";
    }
    FirstSentenceLabel.SetText(text);
    NoData.Hide();
    ShowSavedDate(saved.Year, saved.Month, saved.Day, saved.Hour, saved.Minute);
    ExistData.Show();
  }
  public void Clear()
  {
    FirstSentenceLabel.SetText("");
    FirstSentenceLabel.Clear();
    Category.Hide();
    SaveTexture.Texture = null;
    NoData.Show();
    ExistData.Hide();
    DateLabel.Hide();
    _originalDate?.Hide();
    Month.Hide();
    DayLabel.Hide();
  }
}
