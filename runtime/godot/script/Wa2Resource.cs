// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese compatibility; see ../UPSTREAM.json and ../NOTICE.
// KCAP member decoding independently authored against tools/archives.py and pinned manifests.
using Godot;
using System;
using System.Text;
using System.Collections.Generic;
public class FileEntry
{
	public uint Crypted { get; set; }
	public string FileName { get; set; }
	public uint Offset { get; set; }
	public uint Size { get; set; }
	public string PkgPath { get; set; }
}
public class Wa2Resource
{
	public static string ResPath;
	// public static void Clear()
	// {
	// 	SoundDic.Clear();
	// 	ImageDic.Clear();

	// }
	// public static Dictionary<string, AudioStream> SoundDic { get; private set; } = new();
	// // public static Dictionary<string, FileAccess> PakDir { get; private set; } = new();
	public static Dictionary<string, FileEntry> FileDic { get; private set; } = new();
	// public static Dictionary<string, ImageTexture> ImageDic { get; private set; } = new();
	public static AudioStream LoadOggSound(string path)
	{
		byte[] buffer = LoadFileBuffer(path);

		if (buffer == null)
		{
			return null;
		}
		AudioStream oggStream = AudioStreamOggVorbis.LoadFromBuffer(buffer);
        TrialBgmSequence.Register(oggStream, path, buffer);
        TrialAudio.Register(oggStream, path, buffer);
		return oggStream;
		// SoundDic[path] = oggStream;
	}
	// public static VideoStream GetMovie(string name){
	// 	VideoStream video=new();
	// 	video.File=ResPath+"movie/"+name+"0.mp4";
	// 	return video;
	// }
	public class BgImage
	{
		public Texture2D texture;
		public string Effect;
		public string Mask;
	}
	public static AudioStream LoadWavSound(string path)
	{
		// GD.Print(path);
		byte[] buffer = LoadFileBuffer(path);
		if (buffer == null)
		{
			return null;
		}
		AudioStream wavStream = AudioStreamWav.LoadFromBuffer(buffer);
        TrialAudio.Register(wavStream, path, buffer);
		return wavStream;

	}
	public static Texture2D GetTvImage(int id)
	{
		return GetTgaImage(string.Format("tv{0:D6}.tga", id));
	}
	public static Texture2D GetMaskImage(int id)
	{
		return TrialMask.Load(id); // Original indexed-blue / 32-bit-alpha mask channel.
	}
	public static AudioStream GetVoiceStream(int label, int id, int chr)
	{
		// GD.Print(string.Format("{0:D4}_{1:D4}_{2:D2}.ogg", label, id, chr));
		return GetOggStream(string.Format("{0:D4}_{1:D4}_{2:D2}.ogg", label, id, chr));
	}
	public static AudioStream GetSeStream(int id)
	{
		if (FileDic.ContainsKey(string.Format("se_{0:D4}.wav", id)))
		{
			return GetWavStream(string.Format("se_{0:D4}.wav", id));
		}
		else
		{
			return GetOggStream(string.Format("se_{0:D4}.ogg", id));
		}
	}
	public static AudioStream GetOggStream(string path)
	{
		path = path.ToLower();
		// GD.Print(SoundDic.GetValueOrDefault(path));
		return LoadOggSound(path);
	}
	public static ImageTexture GetCgImage(int id, int no)
	{
		string path = string.Format("v{0:D5}{1:D1}.tga", id, no);
		// GD.Print(path);
		return LoadTgaImage(path, true);

	}
	public static ImageTexture GetCgImage(int id)
	{
		string path = string.Format("v{0:D6}.tga", id);
		// GD.Print(path);
		return LoadTgaImage(path, true);

	}
	public static ImageTexture GetBgImage(int id, int type, int no)
	{
		string path = string.Format("B{0:D4}{1:D1}{2:D1}.tga", id, no, type);
		// GD.Print(path);
		return LoadTgaImage(path, true);

	}
	public static ImageTexture GetChrImage(int id, int type)
	{
		string path = string.Format("{0:S}{1:D6}.tga", Wa2Def.CharDict[id], type);
		// GD.Print(path);
		return TrialColor.Enabled ? TrialColor.LoadCharacter(path) : LoadTgaImage(path, true);

	}
	public static ImageTexture GetTgaImage(string path)
	{
		path = path.ToLower();



		// GD.Print(SoundDic.GetValueOrDefault(path));
		return LoadTgaImage(path);
	}
	public static ImageTexture GetBmpImage(string path)
	{
		path = path.ToLower();



		// GD.Print(SoundDic.GetValueOrDefault(path));
		return LoadBmpImage(path);
	}
	public static ImageTexture LoadTgaImage(string path) => LoadTgaImage(path, false);
	private static ImageTexture LoadTgaImage(string path, bool storyArtwork)
	{
		// ulong start = Time.GetTicksMsec();
		path = path.ToLower();
		byte[] buffer = LoadFileBuffer(path);
		// GD.Print(path);
		if (buffer == null)
		{
			return null;
		}
			using Image image = DecodeTgaPixels(buffer, true);
		ImageTexture tgaImage = ImageTexture.CreateFromImage(image);
		tgaImage.ResourceName=path;
		if (storyArtwork) EnhancedArtwork.Register(image, tgaImage, path);
		return tgaImage;
	}

    // Shared decoder; speculative callers never create/upload an ImageTexture.
    private static Image DecodeTgaPixels(byte[] buffer, bool legacyEffect)
    {
        Image image = EnhancedOriginalResources.ReadyTga(buffer);
        if (image == null)
        {
            image = new();
            image.LoadTgaFromBuffer(buffer);
        }
        if (legacyEffect && Wa2EngineMain.Engine.EffectMode != "") SetImageEffect(image, buffer[17]);
        return image;
    }

    // Main thread only. Read-only snapshot of CURRENT colour settings: future
    // script changes may make this a cache miss. Demand RGBA hash stays authority.
    // An optional ready-only original pair: a miss returns immediately for retry,
    // never archive I/O/TGA decode. Small colour curves retain bounded raw reads.
    // No speculative trace rows, TrialColor.Curves writes or flags.
    public static byte[] ReadStoryArtworkPixels(string path, bool character, out int width, out int height)
    {
        width = height = 0;
        path = path.ToLowerInvariant();
        if (!path.EndsWith(".tga", StringComparison.Ordinal) || !FileDic.ContainsKey(path)) return null;
        if (!EnhancedOriginalResources.TryPrepared(path, out byte[] raw, out Image prepared)) return null;
        using Image image = prepared;
        if (raw == null || raw.Length < 18) return null;
        int w = raw[12] | raw[13] << 8, h = raw[14] | raw[15] << 8;
        bool tallBaseCg = path == "v200000.tga" && w == 1280 && h == 3362 &&
            OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base";
        if (w <= 0 || h <= 0 || ((long)w * h * 4 > 16 * 1024 * 1024 && !tallBaseCg)) return null;
        if (!TrialColor.Enabled && Wa2EngineMain.Engine.EffectMode != "") SetImageEffect(image, raw[17]);
        if (image.IsEmpty() || image.GetWidth() != w || image.GetHeight() != h) return null;
        image.Convert(Image.Format.Rgba8);
        byte[] pixels = image.GetData();
        if (TrialColor.Enabled)
        {
            int chroma = character ? TrialColor.CharacterChroma : TrialColor.BackgroundChroma;
            string primary = character ? TrialColor.CharacterPrimary(Wa2EngineMain.Engine.TimeMode,
                name => FileDic.ContainsKey(name.ToLowerInvariant())) : TrialColor.BackgroundEffect;
            string secondary = character ? TrialColor.CharacterEffect : "";
            pixels = TrialColor.Transform(pixels, chroma, ReadCurve(primary));
            byte[] other = ReadCurve(secondary);
            if (other.Length != 0) pixels = TrialColor.Transform(pixels, 256, other);
        }
        if (pixels.Length != (long)w * h * 4) return null;
        width = w; height = h; return pixels;

        static byte[] ReadCurve(string name)
        {
            if (string.IsNullOrEmpty(name)) return Array.Empty<byte>();
            byte[] data = LoadFileBufferRaw(name.ToLowerInvariant(), 4096);
            if (data == null || data.Length is not (256 or 768 or 1280))
                throw new System.IO.InvalidDataException("Prefetch colour curve is absent or unsupported");
            return data;
        }
    }
	public static void SetImageEffect(Image image, int depth)
	{
		byte[] data = image.GetData();
		byte[] bytes = LoadFileBuffer(Wa2EngineMain.Engine.EffectMode);
		if (bytes.Length == 1280)
		{
			if (bytes != null)
			{
				for (int i = 0; i < data.Length; i += 4)
				{
					int gray = (77 * data[i] + 151 * data[i + 1] + 28 * data[i + 2]) >> 8;
					data[i] = bytes[256 + gray];
					data[i + 1] = bytes[512 + gray];
					data[i + 2] = bytes[768 + gray];
				}
				image.SetData(image.GetWidth(), image.GetHeight(), false, image.GetFormat(), data);
			}
		}
		else if (bytes.Length == 768)
		{
			for (int i = 0; i < data.Length; i += 4)
			{
				int gray = (77 * data[i] + 151 * data[i + 1] + 28 * data[i + 2]) >> 8;
				data[i] = bytes[0 + gray];
				data[i + 1] = bytes[256 + gray];
				data[i + 2] = bytes[512 + gray];
			}
			image.SetData(image.GetWidth(), image.GetHeight(), false, image.GetFormat(), data);
		}
		else if (bytes.Length == 256)
		{
			for (int i = 0; i < data.Length; i += 4)
			{
				int gray = (77 * data[i] + 151 * data[i + 1] + 28 * data[i + 2]) >> 8;
				data[i] = bytes[gray];
				data[i + 1] = bytes[gray];
				data[i + 2] = bytes[gray];
			}
			image.SetData(image.GetWidth(), image.GetHeight(), false, image.GetFormat(), data);
		}

	}
	public static ImageTexture LoadBmpImage(string path)
	{
		path = path.ToLower();
		byte[] buffer = LoadFileBuffer(path);

		if (buffer == null)
		{
			return null;
		}
		Image image = new();
		image.LoadBmpFromBuffer(buffer);
		image.Convert(Image.Format.Rgb8);
		ImageTexture tgaImage = ImageTexture.CreateFromImage(image);
		tgaImage.ResourceName=path;
		return tgaImage;
	}
	public static AudioStream GetWavStream(string path)
	{
		path = path.ToLower();



		// GD.Print(SoundDic.GetValueOrDefault(path));
		return LoadWavSound(path);
	}

	public static AudioStream GetBgmStream(int id, bool loop = false)
	{
		var single = GetOggStream(string.Format("BGM_{0:D3}.OGG", id));
		if (single != null)
		{
			return single;
		}
		else
		{
			if (!loop)
			{
				return GetOggStream(string.Format("BGM_{0:D3}_A.OGG", id));
			}
			else
			{
				return GetOggStream(string.Format("BGM_{0:D3}_B.OGG", id));
			}
		}
	}
    // WA2 research: hash decoded resource reads without exposing content.
    public static byte[] LoadFileBuffer(string path)
    {
        var data = LoadFileBufferRaw(path);
        TrialTrace.Resource(path, FileDic.GetValueOrDefault(path.ToLowerInvariant())?.PkgPath, data);
        return data;
    }
    private static byte[] LoadFileBufferRaw(string path, int limit = 128 * 1024 * 1024)
    {
        var descriptor = EnhancedOriginalResources.Describe(path);
        if (descriptor == null) return null;
        if (EnhancedOriginalResources.TryRaw(descriptor, limit, out byte[] cached)) return cached;
        byte[] bytes = ReadFrozenFileBuffer(descriptor, limit);
        // Demand misses preserve the old single-allocation path. Only the
        // independent preparation worker retains optional cache copies.
        return bytes;
    }
    // Pure bounded archive decoder. Workers receive one frozen descriptor, never
    // consult FileDic/ResPath, and never emit resource-use trace observations.
    internal static byte[] ReadFrozenFileBuffer(EnhancedOriginalResources.Descriptor entry, int limit)
    {
        string path = entry.Name;
        using var file=new System.IO.FileStream(entry.Archive,System.IO.FileMode.Open,System.IO.FileAccess.Read,System.IO.FileShare.Read);
        if(entry.Size>limit||(ulong)entry.Offset+entry.Size>(ulong)file.Length)
            throw new System.IO.InvalidDataException("Archive member bounds");
        file.Seek(entry.Offset,System.IO.SeekOrigin.Begin);
        byte[] stored=new byte[checked((int)entry.Size)];file.ReadExactly(stored);
        if(stored.Length==0||entry.Crypted==0)return stored;
        if(entry.Crypted!=1||stored.Length<8||BitConverter.ToUInt32(stored,0)!=entry.Size)
            throw new System.IO.InvalidDataException("KCAP member header");
        uint length=BitConverter.ToUInt32(stored,4);
        if(length>limit)throw new System.IO.InvalidDataException("KCAP decoded size");
        byte[] output=new byte[length],ring=new byte[4096];
        if(path.EndsWith(".tga",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".bmp",StringComparison.OrdinalIgnoreCase))
            Array.Fill(ring,(byte)0x20,0,0xfee);
        int source=8,destination=0,write=0xfee;
        // The stored size includes the eight-byte compression header. Both
        // streams are bounded to this member; never consume the next entry.
        while(destination<output.Length)
        {
            if(source>=stored.Length)throw new System.IO.InvalidDataException("Truncated KCAP controls");
            int flags=stored[source++];
            for(int bit=0;bit<8&&destination<output.Length;bit++)
            {
                if((flags&(1<<bit))!=0)
                {
                    if(source>=stored.Length)throw new System.IO.InvalidDataException("Truncated KCAP literal");
                    byte value=stored[source++];output[destination++]=value;ring[write]=value;write=(write+1)&4095;
                }
                else
                {
                    if(source+2>stored.Length)throw new System.IO.InvalidDataException("Truncated KCAP match");
                    int low=stored[source++],high=stored[source++],read=low|((high&0xf0)<<4),count=(high&15)+3;
                    if(destination+count>output.Length)throw new System.IO.InvalidDataException("KCAP output overrun");
                    for(int n=0;n<count;n++)
                    {
                        byte value=ring[read];read=(read+1)&4095;output[destination++]=value;
                        ring[write]=value;write=(write+1)&4095;
                    }
                }
            }
        }
        if(source!=stored.Length)throw new System.IO.InvalidDataException("KCAP trailing compressed bytes");
        return output;
    }

	public static void LoadPak(string path)
	{
        EnhancedOriginalResources.IndexChanging();
		string fullPath = System.IO.Path.Combine(ProjectSettings.GlobalizePath(ResPath), path);
		// GD.Print(ProjectSettings.GlobalizePath(ResPath));
		// GD.Print(path);
		try
		{
			using (System.IO.FileStream fs = new System.IO.FileStream(fullPath, System.IO.FileMode.Open, System.IO.FileAccess.Read))
			using (System.IO.BinaryReader reader = new System.IO.BinaryReader(fs))
			{
				uint magic = reader.ReadUInt32();

				if (magic == 0x5041434B) // 'PACK'
				{
					reader.ReadUInt64(); // skip 8 bytes
					uint nentry = reader.ReadUInt32();

					for (int i = 0; i < nentry; i++)
					{
						fs.Seek(16 + i * 44, System.IO.SeekOrigin.Begin);

						uint crypted = reader.ReadUInt32();

						byte[] nameBuffer = reader.ReadBytes(24);
						string fileName = Encoding.GetEncoding("shift_jis")
								.GetString(nameBuffer).ToLower().Replace("\0", "");

						reader.ReadUInt64(); // skip 8 bytes

						uint offset = reader.ReadUInt32();
						uint size = reader.ReadUInt32();

						FileEntry entry = new()
						{
							PkgPath = path,
							Offset = offset,
							Size = size,
							Crypted = crypted,
							FileName = fileName
						};

						FileDic[fileName] = entry;
					}
				}
				else if (magic == 0x0043414C) // 'LAC\x00'
				{
					uint nentry = reader.ReadUInt32();

					for (int i = 0; i < nentry; i++)
					{
						fs.Seek(8 + i * 40, System.IO.SeekOrigin.Begin);

						byte[] nameBuffer = reader.ReadBytes(32);
						for (int j = 0; j < nameBuffer.Length; j++)
						{
							if (nameBuffer[j] != 0)
							{
								nameBuffer[j] = (byte)(~nameBuffer[j] & 0xFF);
							}
						}

						string fileName = Encoding.GetEncoding("shift_jis")
								.GetString(nameBuffer).ToLower().Replace("\0", "");

						uint size = reader.ReadUInt32();
						uint offset = reader.ReadUInt32();

						FileEntry entry = new()
						{
							PkgPath = path,
							Offset = offset,
							Size = size,
							Crypted = 0,
							FileName = fileName
						};

						FileDic[fileName] = entry;
					}
				}
			}
		}
		catch (System.IO.FileNotFoundException ex)
		{
			Wa2EngineMain.Engine.OpenErrorMessage("资源读取失败,\n文件" + fullPath + "不存在");
		}
		catch (System.UnauthorizedAccessException ex)
		{
			Wa2EngineMain.Engine.OpenErrorMessage("访问权限获取失败");
		}
		catch (System.IO.IOException ex)
		{
			Wa2EngineMain.Engine.OpenErrorMessage("资源读取失败,\n文件" + fullPath + "已损坏");
		}

	}

	// 	var nentry=file.get_32()
	// 	for i in nentry:
	// 		file.seek(16+i*44*4)
	// 		var crypted=file.get_32()
	// 		var file_name=file.get_buffer(24*4).get_string_from_utf8()
	// 		file.get_64()
	// 		var offset=file.get_32()
	// 		var size=file.get_32()
	// 		print(file_name)
	// 		print(offset)
	// 		print(size)
	// 	file.Close();
	// }
}
