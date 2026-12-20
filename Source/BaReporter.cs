using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 左下角的女記者：依目前站點的派系換人。圖集 5 欄（聯盟、分離主義者、嫡裔、繭化教會、小丑）× 4 列（平常、說話、眨眼、被點到嚇一跳）
internal static class BaReporter
{
	internal const float Size = 202f, Left = 20f;                    // 版面大小（乘上介面縮放）
	private static readonly string[] order = { "coalition", "separatists", "descendants", "huskcult", "clowns" };
	private const float RareChance = 0.20f;                        // 小丑、教會只有低機率插播
	private static Texture2D atlas, lines, snow; private static string path; private static ContentPackage package;
	private static readonly Random random = new Random();
	private static Location station; private static double lastSeen = -99; private static int main, shown = -1;
	private static float glitch, blink = 3f, mouth, pause, startled, knock; private static bool open;
	private static Faction faction;

	// ───── 開關：只影響自己的畫面，記在自己電腦裡 ─────
	internal const float Button = 30f;                               // 耳麥按鈕邊長
	private static bool on = BaMapSettings.ReporterOn;
	private static float progress = on ? 1f : 0f, hover, hit, press; private static bool over;
	private static Rectangle buttonRect; private static Texture2D icon, box, frame, glow;
	private struct Bit { internal Vector2 Pos, Speed; internal float Size, Age, Life; internal Color Color; }
	private static readonly List<Bit> bits = new List<Bit>();
	internal static bool On => on && path != null;
	internal static float Reveal => progress * progress * (3f - 2f * progress);   // 露出的高度
	internal static float DialShift { get; private set; } = on ? 1f : 0f;         // 方位儀讓位：叫出時先讓開，收起時等快收完才回來
	private static bool Moving => progress > 0f && progress < 1f;

	private static string SavePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Daedalic Entertainment GmbH", "Barotrauma", "ModConfigs", BaMapSettings.SaveFile);

	private static void Load()
	{
		on = BaMapSettings.ReporterOn;
		try { if (File.Exists(SavePath)) { on = File.ReadAllText(SavePath).Contains("reporter=1"); } } catch { }
		progress = DialShift = on ? 1f : 0f; bits.Clear();
	}

	private static void Toggle()
	{
		on = !on; hit = 0.55f; startled = 0f; knock = 0f; if (on) { pause = 0.9f; open = false; }
		try { Directory.CreateDirectory(Path.GetDirectoryName(SavePath)); File.WriteAllText(SavePath, on ? "reporter=1" : "reporter=0"); } catch { }
	}

	internal static void UpdateButton(bool mouseOnMap, float delta)
	{
		if (path == null) { return; }
		bool now = mouseOnMap && buttonRect.Width > 0 && buttonRect.Contains(PlayerInput.MousePosition);
		if (now && PlayerInput.PrimaryMouseButtonClicked()) { Toggle(); SoundPlayer.PlayUISound(GUISoundType.UISwitch); }
		over = now; delta = Math.Min(delta, 0.1f);
		hover = MathHelper.Clamp(hover + (now ? delta : -delta) / 0.16f, 0f, 1f);
		press = MathHelper.Clamp(press + (now && PlayerInput.PrimaryMouseButtonHeld() ? delta / 0.04f : -delta / 0.12f), 0f, 1f);
		hit = Math.Max(hit - delta, 0f);
	}

	private static void Animate(float delta)
	{
		if (on && !atlasReady) { LoadAtlas(); if (progress < 1f) { return; } }       // 圖還沒好先不展開
		progress = on ? Math.Min(1f, progress + delta / 0.7f) : Math.Max(0f, progress - delta / 0.6f);
		float goal = on || progress > 0.3f ? 1f : 0f;
		DialShift += (goal - DialShift) * (1f - MathF.Exp(-delta * (on ? 14f : 9f))); if (Math.Abs(DialShift - goal) < 0.003f) { DialShift = goal; }
		for (int i = bits.Count - 1; i >= 0; i--)
		{
			Bit b = bits[i]; b.Age += delta; if (b.Age >= b.Life) { bits.RemoveAt(i); continue; }
			b.Pos += b.Speed * delta; b.Speed.Y *= 1f - delta * 1.6f; bits[i] = b;
		}
		if (!Moving) { return; }
		spawn += delta * 190f;
		for (; spawn >= 1f; spawn -= 1f)                                  // 位置以畫面邊長為單位：x 0～1、y 由進度線往上
		{
			float w = (float)random.NextDouble();
			bits.Add(new Bit
			{
				Pos = new Vector2((float)random.NextDouble(), Reveal), Speed = new Vector2(((float)random.NextDouble() - 0.5f) * 0.16f, 0.16f + (float)random.NextDouble() * 0.5f),
				Size = (random.NextDouble() < 0.25 ? 1f : 0.35f + (float)random.NextDouble() * 0.45f) / Cells, Life = 0.35f + (float)random.NextDouble() * 0.55f,
				Color = w > 0.82f ? new Color(214, 245, 240, 230) : w > 0.45f ? new Color(96, 212, 204, 204) : new Color(42, 146, 146, 190)
			});
		}
	}
	private static float spawn; private const int Cells = 26, Rows = 7;

	// ───── 干擾（照網頁 JAM）：接近歐羅巴之眼越來越強、熱液廢土深處輕微 ─────
	internal static float Jam { get; private set; }
	private static float jamGoal, swapNext; private static bool nearEye;
	internal static void SetJam(float goal, bool eye) { jamGoal = goal; nearEye = eye; }
	private struct Band { internal float Y0, Y1, Next, Left, Dx, S0, S1, S2, S3; internal int Type, Face, SubN; }
	private static readonly Band[] bands = new Band[9];
	private struct Slice { internal float Next, Left, Dx; }
	private static readonly Slice[] slices = new Slice[18];                       // 突發新聞標題、派系徽章、耳麥鈕，各切 6 條
	private static readonly float[] cuts = new float[7];
	private struct Chunk { internal float Next, Left, Dx, Dy, O, Dim; }
	internal static readonly int ChunkCount = 64;
	private static readonly Chunk[] chunks = new Chunk[ChunkCount];
	private static float R() => (float)random.NextDouble();

	private static void UpdateJam(float delta)
	{
		Jam += (jamGoal - Jam) * (1f - MathF.Exp(-delta * 1.5f)); if (Jam < 1e-4f) { Jam = 0f; }
		if (bands[8].Y1 <= 0f)
		{
			var c = new float[10]; c[0] = 0f; c[9] = 1f; for (int i = 1; i < 9; i++) { c[i] = R(); } Array.Sort(c);
			for (int i = 0; i < 9; i++) { bands[i].Y0 = c[i]; bands[i].Y1 = c[i + 1]; bands[i].Next = R() * 0.1f; }
			cuts[0] = 0f; cuts[6] = 1f; for (int k = 1; k < 6; k++) { cuts[k] = (k + (R() - 0.5f) * 0.8f) / 6f; } Array.Sort(cuts);
		}
		float J = Jam; swapNext -= delta;
		for (int i = 0; i < bands.Length; i++)
		{
			ref Band b = ref bands[i]; b.Next -= delta; b.Left -= delta;
			if (J <= 0.05f || b.Next > 0f) { continue; }
			b.Next = 1f / (8f + R() * 4f);
			if (R() >= 0.05f + 0.95f * J * J) { continue; }
			b.Left = 0.04f + R() * 0.05f + 0.08f * J * J; float q = R();
			if (nearEye && swapNext <= 0f) { swapNext = 1f / (4f + R() * 4f); b.Type = 3; } else { b.Type = J < 0.5f ? (q < 0.6f ? 1 : 0) : (q < 0.5f ? 1 : 2); }
			b.Dx = (R() - 0.5f) * 2f; b.SubN = 2 + random.Next(3); b.Face = (shown + 1 + random.Next(4)) % 5;
			b.S0 = R() < 0.3f ? 0f : (R() - 0.5f) * 2f; b.S1 = R() < 0.3f ? 0f : (R() - 0.5f) * 2f; b.S2 = R() < 0.3f ? 0f : (R() - 0.5f) * 2f; b.S3 = R() < 0.3f ? 0f : (R() - 0.5f) * 2f;
		}
		for (int i = 0; i < slices.Length; i++)
		{
			ref Slice s = ref slices[i]; s.Next -= delta; s.Left -= delta;
			if (J <= 0.01f || s.Next > 0f) { continue; }
			s.Next = 1f / (8f + R() * 4f) * (0.6f + R() * 1.2f);
			if (R() < 0.5f + 0.5f * J) { s.Left = 0.04f + R() * 0.05f; s.Dx = (R() - 0.5f) * 10f * J; }
		}
		for (int i = 0; i < chunks.Length; i++)
		{
			ref Chunk c = ref chunks[i]; c.Next -= delta; c.Left -= delta;
			if (J <= 0.01f || c.Next > 0f) { continue; }
			c.Next = 1f / (8f + R() * 4f);
			if (R() < 0.05f + 0.95f * J * J) { c.Left = 0.04f + R() * 0.05f + 0.08f * J * J; c.Dx = (R() - 0.5f) * (6f + 30f * J); c.Dy = (R() - 0.5f) * 6f * J; c.O = 1.5f + 8f * J; c.Dim = R() < 0.25f * J ? 0.2f : 1f; }
		}
	}

	// 跑馬燈一段字的干擾：回傳位移、色偏量、亮度（沒發作時色偏 0、亮度 1）
	internal static (Vector2 off, float o, float dim) ChunkJam(int index)
	{
		Chunk c = chunks[((index % ChunkCount) + ChunkCount) % ChunkCount];
		return c.Left > 0f && Jam > 0.01f ? (new Vector2(c.Dx, c.Dy), c.O, c.Dim) : (Vector2.Zero, 0f, 1f);
	}

	// 標題、徽章、耳麥鈕：照網頁切 6 條，每條各畫三次（紅影、青影、本體）。呼叫的地方：for (p = 0; p < JamPasses; p++) { JamPass(...); 照 off 和 tint 畫一次 } JamEnd()
	private static Rectangle jamOld; private static bool jamActive;
	internal static int JamPasses => Jam > 0.01f ? 18 : 1;
	internal static void JamPass(SpriteBatch batch, int which, Rectangle area, int pass, out Vector2 off, out Color tint, out bool shadow)
	{
		off = Vector2.Zero; tint = Color.White; shadow = false;
		if (Jam <= 0.01f) { return; }
		int k = pass / 3, kind = pass % 3; Slice s = slices[which * 6 + k]; bool hot = s.Left > 0f; float J = Jam, o = hot ? 2.5f + 6f * J : 0.6f + 1.6f * J, a = hot ? 0.85f : 0.5f, dx = hot ? s.Dx : 0f;
		if (kind == 0)
		{
			GraphicsDevice d = batch.GraphicsDevice; if (!jamActive) { jamOld = d.ScissorRectangle; jamActive = true; }
			int y0 = area.Y + (int)(area.Height * cuts[k]), y1 = area.Y + (int)MathF.Ceiling(area.Height * cuts[k + 1]);
			batch.End(); d.ScissorRectangle = Rectangle.Intersect(jamOld, new Rectangle(area.X - 60, y0, area.Width + 120, Math.Max(1, y1 - y0)));
			batch.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
		}
		if (kind == 0) { off = new Vector2(dx + o, 0f); tint = new Color(255, 30, 90) * a; shadow = true; }
		else if (kind == 1) { off = new Vector2(dx - o, 0f); tint = new Color(0, 220, 255) * a; shadow = true; }
		else { off = new Vector2(dx, 0f); }
	}
	internal static void JamEnd(SpriteBatch batch)
	{
		if (!jamActive) { return; }
		jamActive = false; batch.End(); batch.GraphicsDevice.ScissorRectangle = jamOld;
		batch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
	}

	private static float Hash(int a, int b, int c) { float v = MathF.Sin(a * 127.1f + b * 311.7f + c * 74.7f) * 43758.547f; return v - MathF.Floor(v); }

	// 按鈕用的小圖：耳麥、圓角底、圓角框、上下漸層，直接算出來，不用另外帶圖
	private static void MakeTextures(GraphicsDevice device)
	{
		if (icon != null && !icon.IsDisposed) { return; }
		const int n = 96;
		Texture2D Make(int w, int h, Func<float, float, float> alpha)
		{
			var d = new Color[w * h]; for (int y = 0; y < h; y++) { for (int x = 0; x < w; x++) { d[y * w + x] = new Color(1f, 1f, 1f, MathHelper.Clamp(alpha(x + 0.5f, y + 0.5f), 0f, 1f)); } }
			var t = new Texture2D(device, w, h); t.SetData(d); return t;
		}
		float Box(float x, float y, float cx, float cy, float hw, float hh, float r)
		{
			float qx = Math.Abs(x - cx) - hw + r, qy = Math.Abs(y - cy) - hh + r;
			return MathF.Sqrt(Math.Max(qx, 0f) * Math.Max(qx, 0f) + Math.Max(qy, 0f) * Math.Max(qy, 0f)) + Math.Min(Math.Max(qx, qy), 0f) - r;
		}
		float Line(float x, float y, float ax, float ay, float bx, float by)
		{
			float dx = bx - ax, dy = by - ay, t = MathHelper.Clamp(((x - ax) * dx + (y - ay) * dy) / Math.Max(dx * dx + dy * dy, 1e-5f), 0f, 1f); dx = x - ax - dx * t; dy = y - ay - dy * t; return MathF.Sqrt(dx * dx + dy * dy);
		}
		icon = Make(n, n, (px, py) =>
		{
			float x = px / n * 24f, y = py / n * 24f, e = n / 24f;
			float arc = y <= 11f ? Math.Abs(MathF.Sqrt((x - 12f) * (x - 12f) + (y - 11f) * (y - 11f)) - 7f) : Math.Min(Line(x, y, 5f, 11f, 5f, 13f), Line(x, y, 19f, 11f, 19f, 13f));
			float pads = Math.Min(Math.Abs(Box(x, y, 5.4f, 15.4f, 1.8f, 2.8f, 1.4f)), Math.Abs(Box(x, y, 18.6f, 15.4f, 1.8f, 2.8f, 1.4f)));
			float boom = Math.Min(Line(x, y, 18.6f, 18.2f, 17.6f, 20f), Line(x, y, 17.6f, 20f, 14.2f, 20.8f)), tip = Line(x, y, 13f, 20.8f, 13f, 20.8f) - 0.55f;
			return (0.9f - Math.Min(Math.Min(arc, pads), Math.Min(boom, tip))) * e + 0.5f;
		});
		box = Make(n, n, (x, y) => 0.5f - Box(x, y, 48f, 48f, 46f, 46f, 17f));
		frame = Make(n, n, (x, y) => 2.2f - Math.Abs(Box(x, y, 48f, 48f, 45f, 45f, 16f)));
		glow = Make(1, 64, (x, y) => { float t = y / 64f; return t < 0.18f ? t / 0.18f : 1f - (t - 0.18f) / 0.82f; });
	}

	internal static void DrawButton(SpriteBatch batch, float x, float middle, float ui)
	{
		if (path == null) { return; }
		MakeTextures(batch.GraphicsDevice);
		float size = Button * ui; buttonRect = new Rectangle((int)x, (int)(middle - size * 0.5f), (int)size, (int)size);
		var center0 = new Vector2(x + size * 0.5f, middle); float scale = size / 96f * (1f - 0.12f * press); var origin = new Vector2(48f, 48f);
		for (int pass = 0; pass < JamPasses; pass++)
		{
			JamPass(batch, 2, buttonRect, pass, out Vector2 off, out Color tint, out bool shadow); Vector2 center = center0 + off;
			if (shadow) { batch.Draw(frame, center, null, tint, 0f, origin, scale, SpriteEffects.None, 0f); batch.Draw(icon, center, null, tint, 0f, origin, scale * (0.66f + 0.09f * hover), SpriteEffects.None, 0f); continue; }
			Color fill = Color.Lerp(on ? new Color(20, 66, 68, 190) : new Color(6, 26, 32, 150), new Color(18, 74, 78, 215), hover); fill = Color.Lerp(fill, new Color(62, 166, 160, 220), press);
			Color rim = Color.Lerp(on ? new Color(154, 216, 204, 242) : new Color(154, 216, 204, 128), new Color(189, 240, 232, 255), hover), ink = Color.Lerp(on ? new Color(216, 243, 237, 255) : new Color(154, 216, 204, 185), new Color(234, 251, 248, 255), hover);
			if (hover > 0f) { for (int i = 1; i <= 3; i++) { batch.Draw(box, center, null, new Color(96, 212, 204) { A = (byte)(34f * hover) }, 0f, origin, scale * (1f + 0.10f * i), SpriteEffects.None, 0f); } }
			batch.Draw(box, center, null, fill, 0f, origin, scale, SpriteEffects.None, 0f);
			batch.Draw(frame, center, null, rim, 0f, origin, scale, SpriteEffects.None, 0f);
			batch.Draw(icon, center, null, ink, 0f, origin, scale * (0.66f + 0.09f * hover), SpriteEffects.None, 0f);
			if (hit > 0f) { float t = 1f - hit / 0.55f; t = 1f - (1f - t) * (1f - t); batch.Draw(frame, center, null, new Color(143, 228, 218) { A = (byte)(255f * (1f - t)) }, 0f, origin, size / 96f * (1f + 0.85f * t), SpriteEffects.None, 0f); }
		}
		JamEnd(batch);
	}

	internal static void DrawTip(SpriteBatch batch, float x, float bottom, float ui)
	{
		if (path == null || hover <= 0f) { return; }
		string language = GameSettings.CurrentConfig.Language.Value.ToString().Replace(" ", "").ToLowerInvariant();
		string text = language.Contains("traditionalchinese") ? (on ? "點擊收起播報員" : "點擊顯示播報員") : language.Contains("simplifiedchinese") ? (on ? "点击收起播报员" : "点击显示播报员") : language.Contains("russian") ? (on ? "Скрыть ведущего новостей" : "Показать ведущего новостей") : (on ? "Hide the news reporter" : "Show the news reporter");
		Vector2 size = GUIStyle.SmallFont.MeasureString(text); float pad = 8f * ui, lift = (1f - hover) * 4f * ui;
		var area = new Rectangle((int)x, (int)(bottom - 11f * ui - size.Y - pad + lift), (int)(size.X + pad * 2f), (int)(size.Y + pad));
		GUI.DrawRectangle(batch, area, new Color(2, 12, 16) { A = (byte)(235f * hover) }, isFilled: true); GUI.DrawRectangle(batch, area, new Color(154, 216, 204) { A = (byte)(140f * hover) });
		GUI.DrawString(batch, new Vector2(area.X + pad, area.Y + pad * 0.5f), text, new Color(207, 237, 230) { A = (byte)(255f * hover) }, font: GUIStyle.SmallFont);
	}

	// 頂端亮線、線下的青藍光、缺塊與小方塊、往上飄散的數據方塊。亮線不超出畫面框
	private static void DrawDissolve(SpriteBatch batch, float x, float bottom, float ui)
	{
		if (!Moving && bits.Count == 0) { return; }
		MakeTextures(batch.GraphicsDevice); Texture2D dot = GUI.WhiteTexture; float size = Size * ui, cell = size / Cells, top = bottom - size * Reveal;
		batch.End(); batch.Begin(SpriteSortMode.Deferred, BlendState.Additive, GUI.SamplerState, null, GameMain.ScissorTestEnable);
		float jo = Jam > 0.01f ? size * (0.004f + 0.014f * Jam) : 0f;                        // 干擾時特效也紅青分色（照網頁 fxEnd）
		void Square(float px, float py, float w, float h, Color c, float alpha)
		{
			if (jo > 0f)
			{
				batch.Draw(dot, new Vector2(px + jo, py), null, new Color(c.R, (byte)0, (byte)0, (byte)MathHelper.Clamp(c.A * alpha, 0f, 255f)), 0f, Vector2.Zero, new Vector2(w, h), SpriteEffects.None, 0f);
				batch.Draw(dot, new Vector2(px - jo, py), null, new Color((byte)0, c.G, c.B, (byte)MathHelper.Clamp(c.A * alpha, 0f, 255f)), 0f, Vector2.Zero, new Vector2(w, h), SpriteEffects.None, 0f);
				return;
			}
			batch.Draw(dot, new Vector2(px, py), null, new Color(c.R, c.G, c.B, (byte)MathHelper.Clamp(c.A * alpha, 0f, 255f)), 0f, Vector2.Zero, new Vector2(w, h), SpriteEffects.None, 0f);
		}
		if (Moving)
		{
			float a = Math.Min(1f, Math.Min(progress * 9f, (1f - progress) * 9f)), start = top - size * 0.05f, height = Math.Min(size * 0.27f, bottom - start); int tick = (int)(Timing.TotalTime * 14.0);
			if (height > 1f) { batch.Draw(glow, new Vector2(x, start), new Rectangle(0, 0, 1, Math.Max(1, (int)(64f * height / (size * 0.27f)))), new Color(84, 206, 198) { A = (byte)(107f * a) }, 0f, Vector2.Zero, new Vector2(size, size * 0.27f / 64f), SpriteEffects.None, 0f); }
			int first = (int)MathF.Ceiling(Cells * (1f - Reveal));
			for (int j = 0; j < Rows && first + j < Cells; j++)
			{
				for (int i = 0; i < Cells; i++)
				{
					float h = Hash(i + 50, first + j, tick), px = x + i * cell + 0.5f, py = bottom - size + (first + j) * cell + 0.5f, w = cell - 1f;
					if (h > 0.965f) { Square(px, py, w, w, new Color(214, 245, 240, 217), a); }
					else if (h > 0.86f + 0.018f * j) { Square(px, py, w, w, new Color(72, 190, 184, 158 - 15 * j), a); }
					else if (h < 0.07f) { var c = new Color(122, 220, 210, 153); Square(px, py, w, 1f, c, a); Square(px, py + w - 1f, w, 1f, c, a); Square(px, py, 1f, w, c, a); Square(px + w - 1f, py, 1f, w, c, a); }
				}
			}
			foreach (var (thick, alpha) in new[] { (size * 0.05f, 0.10f), (size * 0.022f, 0.22f), (Math.Max(1.4f, size * 0.009f), 1f) })
			{
				Square(x, top - thick * 0.5f, size, thick, alpha >= 1f ? new Color(214, 246, 240, 255) : new Color(66, 190, 184, 255), alpha * a);
			}
		}
		foreach (Bit b in bits)
		{
			float t = b.Age / b.Life, fade = MathF.Pow(1f - t, 1.3f), z = b.Size * size * (0.55f + 0.45f * fade);
			Square(x + b.Pos.X * size - z * 0.5f, bottom - b.Pos.Y * size - z * 0.5f, z, z, b.Color, fade);
		}
		batch.End(); batch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
	}

	internal static void Find(ContentPackage p, string folder)
	{
		string f = Path.Combine(folder, "reporters.png");
		path = File.Exists(f) ? f : null; package = p; Load();
	}

	internal static Faction Faction => faction;
	internal static bool HasEmblem => faction?.Prefab != null && (faction.Prefab.IconSmall ?? faction.Prefab.Icon) != null;
	internal static bool Ready => path != null;

	internal static void Update(CampaignMode campaign, Location here, float delta, bool newsRunning)
	{
		UpdateJam(Math.Min(delta, 0.1f));
		if (path == null) { faction = here.Faction ?? faction; return; }      // 沒有播報員的圖時只管派系標誌
		Animate(delta);
		double now = Timing.TotalTime; bool opened = now - lastSeen > 1.0; lastSeen = now;
		if (here != station || opened || shown < 0)
		{
			station = here;
			int owner = Index(here.Faction);
			if (owner is >= 0 and < 3) { main = owner; }              // 沒有派系的站點（廢棄站等）：沿用上一家的記者
			int next = main, guest = Index(here.SecondaryFaction);
			if (guest >= 3 && random.NextDouble() < RareChance) { next = guest; }
			if (next != shown) { shown = next; glitch = 0.45f; }
			faction = campaign.Factions.FirstOrDefault(f => Index(f) == shown) ?? here.Faction;
		}
		glitch = Math.Max(glitch - delta, 0f); knock = Math.Max(knock - delta, 0f);
		blink -= delta; if (blink < -0.13f) { blink = 2.4f + (float)random.NextDouble() * 3.8f; }
		if (startled > 0f) { startled -= delta; open = false; blink = Math.Max(blink, 0.6f); if (startled <= 0f) { pause = 0.5f; } return; }
		if (pause > 0f || !newsRunning) { pause -= delta; open = false; return; }
		mouth -= delta;
		if (mouth <= 0f)
		{
			open = !open; mouth = open ? 0.30f + (float)random.NextDouble() * 0.28f : 0.26f + (float)random.NextDouble() * 0.28f;
			if (!open && random.NextDouble() < 0.2) { pause = 0.8f + (float)random.NextDouble() * 1.2f; }   // 換氣
		}
	}

	// 小彩蛋：點她一下會嚇一跳
	internal static void Poke()
	{
		if (!On || Moving || shown < 0 || startled > 0.9f) { return; }
		startled = 1.5f; knock = 0.48f;               // 像敲了一下螢幕：錯位、雪花、亮度跳動，不到半秒
	}

	private static int Index(Faction f) => f == null ? -1 : Array.IndexOf(order, f.Prefab.Identifier.Value.ToLowerInvariant());

	// 圖在背景解開，第一次打開地圖不會頓；沒開播報員的人完全不讀
	private static Task<Texture2D> loading; private static bool atlasReady => atlas != null && !atlas.IsDisposed;

	private static void LoadAtlas()
	{
		if (loading == null) { string file = path; ContentPackage p = package; loading = Task.Run(() => TextureLoader.FromFile(file, compress: false, mipmap: true, contentPackage: p)); return; }
		if (!loading.IsCompleted) { return; }
		Task<Texture2D> done = loading; loading = null;
		atlas = done.IsCompletedSuccessfully ? done.Result : null;
		if (atlas == null) { path = null; }
	}

	internal static bool Changing => Moving || Math.Abs(DialShift - (on ? 1f : 0f)) > 0f;

	internal static void Draw(SpriteBatch batch, float x, float bottom, float ui)
	{
		if (path == null || shown < 0 || (progress <= 0f && bits.Count == 0)) { return; }
		if (atlas == null || atlas.IsDisposed) { LoadAtlas(); return; }
		if (lines == null || lines.IsDisposed)
		{
			lines = new Texture2D(batch.GraphicsDevice, 1, 4);
			lines.SetData(new[] { new Color(0, 0, 0, 70), new Color(0, 0, 0, 34), Color.Transparent, Color.Transparent });
		}
		int cell = atlas.Width / 5, row = startled > 0f ? 3 : blink <= 0f ? 2 : open ? 1 : 0; float size = Size * ui;
		if (startled > 1.2f) { x += MathF.Sin((1.5f - startled) * 62f) * 3.5f * ui * (startled - 1.2f) / 0.3f; }     // 輕輕抖一下
		float full = bottom - size; int firstRow = Moving ? (int)MathF.Ceiling(Cells * (1f - Reveal)) : 0; float solid = Moving ? Math.Min(full + (firstRow + Rows) * size / Cells, bottom) : progress <= 0f ? bottom : full;
		if (Moving)
		{
			int tick = (int)(Timing.TotalTime * 14.0);
			for (int r = 0; r < Rows && firstRow + r < Cells; r++)
			{
				for (int c = 0; c < Cells; c++)
				{
					if (Hash(c, firstRow + r, tick) >= (r + 0.6f) / Rows) { continue; }
					int sx = cell * c / Cells, sy = cell * (firstRow + r) / Cells, l = (int)MathF.Round(x + size * c / Cells), u = (int)MathF.Round(full + size * (firstRow + r) / Cells);
					batch.Draw(atlas, new Rectangle(l, u, (int)MathF.Round(x + size * (c + 1) / Cells) - l, (int)MathF.Round(full + size * (firstRow + r + 1) / Cells) - u), new Rectangle(shown * cell + sx, row * cell + sy, cell / Cells + 1, cell / Cells + 1), new Color(236, 250, 247));
				}
			}
		}
		const int strips = 23; float jump = Math.Max(glitch / 0.45f, knock > 0.12f ? 0.30f * (float)random.NextDouble() : 0f);
		if (Jam > 0.01f && !Moving && progress >= 1f) { DrawJammed(batch, x, bottom, size, cell, row, jump); }
		else for (int i = 0; i < strips; i++)
		{
			int a = cell * i / strips, b = cell * (i + 1) / strips; float ya = bottom - size + size * a / cell, yb = bottom - size + size * b / cell;
			if (yb <= solid) { continue; }
			if (ya < solid) { a += (int)((solid - ya) / size * cell); ya = solid; }
			float shift = jump <= 0f ? 0f : ((float)random.NextDouble() - 0.5f) * size * 0.5f * jump * (random.NextDouble() < 0.6 ? 1f : 0f);
			var target = new Rectangle((int)MathF.Round(x + shift), (int)MathF.Round(ya), (int)MathF.Round(size), (int)MathF.Round(yb) - (int)MathF.Round(ya));
			batch.Draw(atlas, target, new Rectangle(shown * cell, row * cell + a, cell, b - a), Color.Lerp(new Color(236, 250, 247), new Color(120, 235, 215), jump));
		}
		if (knock > 0f)
		{
			float k = knock / 0.48f;
			if (snow == null || snow.IsDisposed)
			{
				var d = new Color[128 * 128]; for (int i = 0; i < d.Length; i++) { int v = random.Next(120, 256); d[i] = new Color(v, v, v) { A = (byte)(random.NextDouble() < 0.42 ? random.Next(60, 220) : 0) }; }
				snow = new Texture2D(batch.GraphicsDevice, 128, 128); snow.SetData(d);
			}
			var frame = new Rectangle((int)(x + size * 0.04f), (int)(bottom - size * 0.96f), (int)(size * 0.92f), (int)(size * 0.96f));
			batch.Draw(snow, frame, new Rectangle(random.Next(0, 32), random.Next(0, 32), 96, 96), new Color(200, 245, 236) { A = (byte)(150f * k) });
			int band = (int)(frame.Height * (0.10f + 0.12f * (float)random.NextDouble())), by = frame.Y + random.Next(0, Math.Max(1, frame.Height - band));
			batch.Draw(snow, new Rectangle(frame.X, by, frame.Width, band), new Rectangle(0, random.Next(0, 120), 128, 6), new Color(225, 255, 248) { A = (byte)(210f * k) });      // 一條橫向干擾
		}
		// 影像訊號的細掃描線
		float step = Math.Max(4f * ui, 3f), drift = (float)(Timing.TotalTime * 9.0 % step);
		for (float y = Math.Max(bottom - size * 0.96f, bottom - size * Reveal) + drift; y < bottom - step; y += step)
		{
			batch.Draw(lines, new Rectangle((int)(x + size * 0.04f), (int)y, (int)(size * 0.92f), (int)MathF.Ceiling(step)), Color.White * 0.55f);
		}
		DrawDissolve(batch, x, bottom, ui);
	}

	// 干擾中的頭像（照網頁）：48 條掃描列，紅綠藍三色各自錯開、疊在全黑底上（等於先在透明暫存合成再貼，不會把底下加亮）；
	// 發作的條：撕成幾段各自左右移、整塊錯位加大色偏、接近終點時閃出別的記者；強干擾時多兩條紅青細線
	private static void DrawJammed(SpriteBatch batch, float x, float bottom, float size, int cell, int row, float jump)
	{
		GraphicsDevice d = batch.GraphicsDevice; Rectangle old = d.ScissorRectangle; var area = new Rectangle((int)x, (int)(bottom - size), (int)size, (int)size);
		batch.End(); d.ScissorRectangle = Rectangle.Intersect(old, area);
		batch.Begin(SpriteSortMode.Deferred, null, GUI.SamplerState, null, GameMain.ScissorTestEnable);
		batch.Draw(GUI.WhiteTexture, area, Color.Black);
		batch.End(); batch.Begin(SpriteSortMode.Deferred, BlendState.Additive, GUI.SamplerState, null, GameMain.ScissorTestEnable);
		const int n = 48; float J = Jam, baseO = size * (0.004f + 0.014f * J); bool any = false;
		Color[] ch = { new Color(236, 0, 0), new Color(0, 250, 0), new Color(0, 0, 247) };
		for (int i = 0; i < n; i++)
		{
			float v = (i + 0.5f) / n, dx = jump > 0f && random.NextDouble() < 0.6 ? ((float)random.NextDouble() - 0.5f) * size * 0.5f * jump : 0f, o = baseO; int face = shown;
			for (int k = 0; k < bands.Length; k++)
			{
				Band b = bands[k]; if (v < b.Y0 || v >= b.Y1 || b.Left <= 0f) { continue; }
				any = true;
				if (b.Type == 1) { int ix = Math.Min(b.SubN - 1, (int)((v - b.Y0) / Math.Max(b.Y1 - b.Y0, 1e-4f) * b.SubN)); dx += (ix == 0 ? b.S0 : ix == 1 ? b.S1 : ix == 2 ? b.S2 : b.S3) * size * 0.28f * J; }
				else if (b.Type == 2) { dx += b.Dx * size * 0.14f * J; o = size * (0.03f + 0.05f * J); }
				else if (b.Type == 3) { face = b.Face; }
				if (b.Type != 0) { o = Math.Max(o, size * 0.02f * J); }
				break;
			}
			int a0 = cell * i / n, a1 = cell * (i + 1) / n; int ya = (int)MathF.Round(bottom - size + size * i / n), yb = (int)MathF.Round(bottom - size + size * (i + 1) / n);
			for (int k = 0; k < 3; k++)
			{
				float xx = x + dx + o * (1 - k); var src = new Rectangle(face * cell, row * cell + a0, cell, Math.Max(1, a1 - a0));
				batch.Draw(atlas, new Rectangle((int)MathF.Round(xx), ya, (int)MathF.Round(size), yb - ya), src, ch[k]);
				if (Math.Abs(dx) > 1f) { batch.Draw(atlas, new Rectangle((int)MathF.Round(xx - Math.Sign(dx) * size), ya, (int)MathF.Round(size), yb - ya), src, ch[k]); }
			}
		}
		if (J > 0.5f && any)
		{
			for (int k = 0; k < 2; k++) { batch.Draw(GUI.WhiteTexture, new Rectangle(area.X, area.Y + (int)(R() * size), area.Width, Math.Max(1, (int)(1f + R() * 2f))), (k % 2 == 1 ? new Color(0, 220, 255) : new Color(255, 40, 140)) * 0.45f); }
		}
		batch.End(); d.ScissorRectangle = old;
		batch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
	}

	internal static void Dispose() { loading = null; atlas?.Dispose(); atlas = null; lines?.Dispose(); lines = null; snow?.Dispose(); snow = null; foreach (Texture2D t in new[] { icon, box, frame, glow }) { t?.Dispose(); } icon = box = frame = glow = null; bits.Clear(); buttonRect = Rectangle.Empty; faction = null; shown = -1; station = null; }
}
