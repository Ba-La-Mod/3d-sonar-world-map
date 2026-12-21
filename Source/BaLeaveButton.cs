using System;
using Barotrauma;
using Ba.MainMenu;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 哨站裡畫面正上方「選擇任務並離開 [站名]」與多人的「準備確認」：換成大地圖同一套樣子
// （控制台按鍵：實心底、統一細框、下緣厚度、按下會往下沉；站點標籤的小三角、迷你聲納、枝條底線與流動的航線刻度；
// 迷你聲納每轉一圈有一道淡亮線掃過、滑過時掃描亮線、按下時閃亮；準備確認冷卻時由下往上填回原色；警告整組轉紅）。
// 功能、文字、出現時機全部照原版：原版建立按鈕時把它自己的外框和文字藏起來，掛一個自己的繪製元件上去。
// 效能：只在原版本來就要畫這顆按鈕時才畫，不碰其他介面、不每格掃描；小圖只在第一次或尺寸改變時算一次。
internal static class BaLeaveButton
{
	internal static readonly Color Line = new Color(154, 216, 204), Hi = new Color(207, 237, 230), WarnLine = new Color(242, 110, 92), WarnHi = new Color(250, 200, 190), WarnText = new Color(242, 164, 154);
	private static Texture2D tri, wedge, ring, disc, band, round, rim;
	private static double mainHover = -9, readyHover = -9, mainPress = -9, readyPress = -9, readyDone = -9; private static bool mainWasHover, readyWasHover, mainWasPress, readyWasPress, readyWasCool;
	private const float SweepPeriod = 11.4f;   // 跟大地圖的旋轉聲納同一個週期

	internal static void Attach(Harmony h)
	{
		h.Patch(AccessTools.Method(typeof(CampaignMode), "CreateEndRoundButton"), postfix: new HarmonyMethod(AccessTools.Method(typeof(BaLeaveButton), nameof(CreatedPostfix))));
		h.Patch(AccessTools.Method(typeof(MultiPlayerCampaign), "CreateButtons"), postfix: new HarmonyMethod(AccessTools.Method(typeof(BaLeaveButton), nameof(ButtonsPostfix))));
	}

	internal static void Dispose()
	{
		foreach (Texture2D t in new[] { tri, wedge, ring, disc, band, round, rim }) { t?.Dispose(); }
		tri = wedge = ring = disc = band = round = rim = null; fitFor = null; fitTip = null; fitText = null;
	}

	// 大地圖的掃描角度也用同一條公式，兩邊轉到的位置一致
	internal static float SweepAngle => (float)(Timing.TotalTime * MathHelper.TwoPi / SweepPeriod % MathHelper.TwoPi);

	private static void CreatedPostfix(GUIButton __result)
	{
		try
		{
			if (__result == null) { return; }
			__result.Pulse = false;
			Hide(__result);
			new GUICustomComponent(new RectTransform(Vector2.One, __result.RectTransform), (sb, c) => DrawMain(sb, __result), null) { CanBeFocused = false };
		}
		catch (Exception e) { BaLog.LogError("離開按鈕維持原版：" + e.Message); }
	}

	private static void ButtonsPostfix(MultiPlayerCampaign __instance)
	{
		try
		{
			GUIButton r = __instance?.ReadyCheckButton;
			if (r == null) { return; }
			Hide(r);
			new GUICustomComponent(new RectTransform(Vector2.One, r.RectTransform), (sb, c) => DrawReady(sb, r), null) { CanBeFocused = false };
		}
		catch (Exception e) { BaLog.LogError("準備確認維持原版：" + e.Message); }
	}

	// 原版的外框、文字、圖示都是子元件，藏起來；按鈕本身照樣接收滑鼠
	private static void Hide(GUIButton b)
	{
		foreach (GUIComponent c in b.Children) { if (c is not GUICustomComponent) { c.Visible = false; } }
	}

	private static float U => GUI.Scale;
	// 尺寸全部照預覽頁（預覽 1 像素＝遊戲 1.5 個介面單位）
	private static (GUIFont font, float scale) TextFont(float u)
	{
		string lang = GameSettings.CurrentConfig.Language.Value.ToString().ToLowerInvariant();
		GUIFont f = lang.Contains("chinese") || lang.Contains("japanese") || lang.Contains("korean") ? GUIStyle.LargeFont : GUIStyle.SubHeadingFont;
		return (f, f.Size > 0 ? 20.25f * u / f.Size : 1f);
	}
	// 官方有些字型（英文等語言的 SubHeading）畫的時候會自動轉成大寫，但量寬度時不會：先自己轉好再量、再畫，寬度才對得上
	internal static string Caps(GUIFont f, string s) => f != null && f.ForceUpperCase && s != null ? s.ToUpper() : s;
	private static string fitText, fitShow; private static RichString fitTip; private static GUIButton fitFor; private static float fitU; private static int fitWant;   // 文字或縮放有變才重算；fitShow＝要顯示的字（照原版截好的）
	// 最後一道保證（照原版的做法）：要畫之前量一次，比框裡放得下的寬度長就截短加「...」。不管前面寬度怎麼算，字都不會超出框
	private static string clipIn, clipOut; private static float clipAvail, clipScale;
	private static string Clip(GUIFont f, string s, float scale, float avail)
	{
		if (s == clipIn && avail == clipAvail && scale == clipScale) { return clipOut; }
		clipIn = s; clipAvail = avail; clipScale = scale; clipOut = s;
		if (string.IsNullOrEmpty(s) || f.MeasureString(s).X * scale <= avail) { return s; }
		string core = s.EndsWith("...", StringComparison.Ordinal) ? s.Substring(0, s.Length - 3) : s;
		while (core.Length > 1 && f.MeasureString(core + "...").X * scale > avail) { core = core.Substring(0, core.Length - 1); }
		return clipOut = core.TrimEnd() + "...";
	}

	// 顯示的字照原版：原版的框固定 450 寬，字放不下就截成「...」，滑鼠移上去看全名。
	// 我們的字比原版大，所以框的寬度跟著「原版會顯示的那串字」走；哪些站名被截、截在哪裡，都跟原版一樣。
	// 原版每一格照「按鈕現在的寬度」截字，所以按鈕不能比原版窄（不然拿到的字比原版短）；比原版寬時自己再照 450 截一次。
	// 回傳 false＝按鈕比原版窄、拿到的字被截得比原版短：這一格先調回原版寬度、不畫，下一格就拿得到原版的字
	private static bool Fit(GUIButton b, float u)
	{
		GUIFont font = b.Font; string text = b.Text?.Value ?? "";
		int h = (int)(37.5f * u), wv = (int)(450f * GUI.xScale * (GUI.IsUltrawide ? 3f : 1f));   // 原版的框寬（CampaignMode.CreateEndRoundButton）
		Point now = b.RectTransform.NonScaledSize; bool cut = text.EndsWith("...", StringComparison.Ordinal);
		if (!ReferenceEquals(b, fitFor)) { fitFor = b; fitText = null; fitTip = null; }   // 每回合是新的按鈕：重算一次（提示要補在新按鈕上）
		if (cut && now.X < wv - 1) { fitText = null; b.RectTransform.NonScaledSize = new Point(wv, h); return false; }
		if (text != fitText || u != fitU)
		{
			var (tf, ts) = TextFont(u);
			string core = cut ? text.Substring(0, text.Length - 3) : text, lim = ToolBox.LimitString(core, font, wv - 5).Value, show;
			if (lim != core) { show = lim; }                                   // 原版在 450 寬會截：用原版截出來的那串
			else if (!cut) { show = text; }                                    // 原版放得下：完整的字
			else if (now.X > wv + 1 && fitShow != null && fitShow.EndsWith("...", StringComparison.Ordinal) && core.StartsWith(fitShow.Substring(0, fitShow.Length - 3), StringComparison.Ordinal)) { show = fitShow; }   // 按鈕比原版寬一點點時，同一個站名拿到的字會多一兩個：維持原本那串，寬度不來回跳
			else { show = text; }                                              // 按鈕剛好是原版寬度時拿到的，就是原版的字
			int want0 = (int)(69f * u + tf.MeasureString(Caps(tf, show)).X * ts + 21f * u);
			if (show.EndsWith("...", StringComparison.Ordinal)) { want0 = Math.Max(want0, wv); }
			else
			{
				// 照原版截字的算法（「...」寬＋逐字寬＋5）再多留 5%，原版就不會把完整的字截掉，寬度不會來回跳
				float need = font.MeasureString("...").X + 5f + 4f * u; foreach (char ch in text) { need += font.MeasureString(ch.ToString()).X; }
				want0 = Math.Max(want0, (int)(need * 1.05f));
			}
			fitText = text; fitU = u; fitWant = want0; fitShow = show;
			// 原版只有在「它自己截了字」時才把全名放進滑鼠提示；我們的按鈕比較寬、原版沒截但我們照 450 截了的時候，自己補上（警告時提示是警告文字，不動）
			if (fitTip != null && ReferenceEquals(b.ToolTip, fitTip)) { b.ToolTip = null; }   // 上一次自己補的提示，換字了就收掉
			fitTip = null;
			if (!cut && show != text && !(b.Color.R > b.Color.G + 40)) { fitTip = text; b.ToolTip = fitTip; }
		}
		int want = fitWant;
		if (Math.Abs(now.X - want) > 1 || now.Y != h) { b.RectTransform.NonScaledSize = new Point(want, h); }
		return true;
	}

	private static void DrawMain(SpriteBatch sb, GUIButton b)
	{
		if (!b.Visible) { return; }
		float u = U; if (!Fit(b, u)) { return; }
		MakeTextures(sb.GraphicsDevice);
		double now = Timing.TotalTime;
		Rectangle r0 = b.Rect;
		bool warn = b.Color.R > b.Color.G + 40;                 // 原版遇到打撈目標還沒放進潛艇時把按鈕染紅
		Color line = warn ? WarnLine : Line, hi = warn ? WarnHi : Hi;
		bool hover = b.State == GUIComponent.ComponentState.Hover || b.State == GUIComponent.ComponentState.HoverSelected, press = b.State == GUIComponent.ComponentState.Pressed;
		if (hover && !mainWasHover) { mainHover = now; }
		if (press && !mainWasPress) { mainPress = now; }
		mainWasHover = hover; mainWasPress = press;
		Rectangle r = r0; if (press) { r.Offset(0, (int)(3f * u)); }   // 按下去整顆往下沉

		Key(sb, r, line, hi, hover, press, mainHover, mainPress, true, u);

		// 迷你聲納：圓圈＋跟大地圖同步旋轉的掃描扇形＋中心小點
		float rad = 12.75f * u; var center = new Vector2(r.X + 12f * u + rad, r.Center.Y);
		sb.Draw(wedge, center, null, hi * 0.95f, SweepAngle, new Vector2(32f), rad * 2f / 64f, SpriteEffects.None, 0f);
		sb.Draw(ring, center, null, line * 0.8f, 0f, new Vector2(32f), rad * 2f / 64f, SpriteEffects.None, 0f);
		sb.Draw(disc, center, null, hi, 0f, new Vector2(8f), 3f * u / 16f, SpriteEffects.None, 0f);
		// 站點標籤那種小三角
		sb.Draw(tri, new Vector2(r.X + 48f * u, r.Center.Y), null, line, 0f, new Vector2(0f, 8f), 12f * u / 16f, SpriteEffects.None, 0f);
		// 文字（原版的字）
		var (font, fs) = TextFont(u); string text = Clip(font, Caps(font, fitShow ?? b.Text?.Value ?? ""), fs, r.Width - 81f * u); Vector2 size = font.MeasureString(text) * fs;   // 81＝左邊 69＋右邊最少留 12（平常右邊留 21，所以平常不會截到）
		font.DrawString(sb, text, new Vector2(r.X + 69f * u, r.Center.Y - size.Y * 0.5f), hover ? Color.White : hi, 0f, Vector2.Zero, fs, SpriteEffects.None, 0f);

		// 枝條底線：從左邊小圈出發，貫穿出發鍵和準備確認，下面掛航線刻度，刻度緩緩往右流動
		GUIButton ready = (GameMain.GameSession?.Campaign as MultiPlayerCampaign)?.ReadyCheckButton;
		bool hasReady = ready != null && ready.Visible;
		if (hasReady) { PlaceReady(b, ready, u); }
		float y = r0.Bottom + 10.5f * u, x0 = r0.X - 19.5f * u, x1 = hasReady && Math.Abs(ready.Rect.X - r0.Right) < 60f * u ? ready.Rect.Right + 3f * u : r0.Right + 3f * u;   // 準備確認沒貼好時底線只畫到出發鍵
		float lw = Math.Max(1f, 1.5f * u);
		GUI.DrawLine(sb, new Vector2(x0, y), new Vector2(x1, y), line * 0.7f, 0f, lw);
		float flow = (float)(now % 1.6 / 1.6) * 16.5f * u;
		for (float x = x0 + 21f * u + flow; x < x1; x += 16.5f * u) { GUI.DrawLine(sb, new Vector2(x, y + 1.5f * u), new Vector2(x, y + 6f * u), line * 0.45f, 0f, lw); }
		sb.Draw(disc, new Vector2(x0, y), null, line * 0.9f, 0f, new Vector2(8f), 7.5f * u / 15f, SpriteEffects.None, 0f);
		sb.Draw(disc, new Vector2(x0, y), null, new Color(6, 20, 26), 0f, new Vector2(8f), 4.5f * u / 15f, SpriteEffects.None, 0f);

		// 警告：底線下面一行原版的警告文字，前面一個紅色小三角
		if (warn && b.ToolTip != null)
		{
			string w = b.ToolTip.SanitizedValue; GUIFont small = GUIStyle.SmallFont; Vector2 ws = small.MeasureString(w);
			float wy = y + 10f * u, wx = r0.Center.X - (ws.X + 14f * u) * 0.5f;
			sb.Draw(tri, new Vector2(wx, wy + ws.Y * 0.5f), null, WarnLine, 0f, new Vector2(0f, 8f), 10f * u / 16f, SpriteEffects.None, 0f);
			small.DrawString(sb, w, new Vector2(wx + 14f * u, wy), WarnText, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0f);
		}
	}

	// 準備確認緊貼在出發鍵右邊（原版是隔一段距離的另一顆）
	private static void PlaceReady(GUIButton main, GUIButton ready, float u)
	{
		int s = (int)(37.5f * u), gap = (int)(10.5f * u);
		if (ready.RectTransform.NonScaledSize != new Point((int)(43.5f * u), s)) { ready.RectTransform.NonScaledSize = new Point((int)(43.5f * u), s); }
		// 原版這顆按鈕本身帶著相對位置，直接指定座標會疊加被推出畫面；改成量出跟目標差多少就補多少，一步對準
		int dx = main.Rect.Right + gap - ready.Rect.X, dy = main.Rect.Top - ready.Rect.Top;
		if (dx != 0 || dy != 0) { ready.RectTransform.AbsoluteOffset += new Point(dx, dy); }
	}

	private static void DrawReady(SpriteBatch sb, GUIButton b)
	{
		if (!b.Visible) { return; }
		float u = U; MakeTextures(sb.GraphicsDevice); double now = Timing.TotalTime;
		bool hover = b.State == GUIComponent.ComponentState.Hover || b.State == GUIComponent.ComponentState.HoverSelected, press = b.State == GUIComponent.ComponentState.Pressed;
		if (hover && !readyWasHover) { readyHover = now; }
		if (press && !readyWasPress) { readyPress = now; }
		readyWasHover = hover; readyWasPress = press;
		Rectangle r = b.Rect; if (press) { r.Offset(0, (int)(3f * u)); }
		// 準備確認冷卻（原版約 60 秒）：整格先變暗、勾勾變灰，按鍵原本的顏色由下往上把暗色填掉，填滿時閃一下
		float cool = ReadyCheck.ReadyCheckCooldown > DateTime.Now ? MathHelper.Clamp((float)(ReadyCheck.ReadyCheckCooldown - DateTime.Now).TotalSeconds / 60f, 0f, 1f) : 0f;
		if (readyWasCool && cool <= 0f) { readyDone = now; }
		readyWasCool = cool > 0f;
		Key(sb, r, Line, Hi, hover && cool <= 0f, press, readyHover, Math.Max(readyPress, readyDone), false, u);
		if (cool > 0f)
		{
			int dark = (int)(r.Height * cool);
			if (dark > 0) { Nine(sb, round, new Rectangle(r.X, r.Y, r.Width, dark), Math.Min(4.5f * u, dark * 0.5f), new Color(2, 10, 12) * 0.78f); }
			GUI.DrawLine(sb, new Vector2(r.X + 1f, r.Y + dark), new Vector2(r.Right - 1f, r.Y + dark), Hi * 0.45f, 0f, Math.Max(1f, u));
		}
		Color ink = cool > 0f ? Line * 0.4f : hover ? Color.White : Hi;
		var c = new Vector2(r.Center.X, r.Center.Y); float w = Math.Max(2f, 2.7f * u);
		Vector2 p1 = c + new Vector2(-7.9f, 0.56f) * u, p2 = c + new Vector2(-2.8f, 5.6f) * u, p3 = c + new Vector2(7.9f, -5.1f) * u;
		Vector2 Px(Vector2 v) => new Vector2(MathF.Round(v.X) + 0.5f, MathF.Round(v.Y) + 0.5f);   // 對齊像素
		p1 = Px(p1); p2 = Px(p2); p3 = Px(p3); Vector2 d1 = Vector2.Normalize(p2 - p1), d2 = Vector2.Normalize(p3 - p2);
		GUI.DrawLine(sb, p1, p2 + d1 * (w * 0.5f), ink, 0f, w); GUI.DrawLine(sb, p2 - d2 * (w * 0.5f), p3, ink, 0f, w);   // 兩段在轉角各多延伸半個線寬，底部不留缺口
	}

	// 控制台按鍵：下緣厚度（按下時變薄）、實心底、上緣一條細亮邊、統一細框；滑過與迷你聲納每轉一圈時掃過亮線；按下時閃亮
	internal static void Key(SpriteBatch sb, Rectangle r, Color line, Color hi, bool hover, bool press, double hoverStart, double pressStart, bool idle, float u)
	{
		double now = Timing.TotalTime; float th = Math.Max(1f, 1.5f * u), cr = 4.5f * u;
		Nine(sb, round, new Rectangle(r.X, r.Y + (int)((press ? 1.5f : 4.5f) * u), r.Width, r.Height), cr, new Color(4, 16, 20) * 0.95f);   // 下緣厚度（按下時變薄）
		Nine(sb, round, r, cr, hover ? new Color(22, 64, 68) * 0.98f : new Color(14, 44, 48) * 0.96f);
		GUI.DrawLine(sb, new Vector2(r.X + cr, r.Y + th * 1.5f), new Vector2(r.Right - cr, r.Y + th * 1.5f), hi * 0.15f, 0f, th);   // 上緣細亮邊
		float f = (float)(now - pressStart) / 0.45f;
		if (f >= 0f && f < 1f) { Nine(sb, round, r, cr, hi * (0.28f * (1f - f))); }
		float t = (float)(now - hoverStart) / 0.7f;
		if (t >= 0f && t < 1f) { Band(sb, r, 1f - (1f - t) * (1f - t), hi * (0.55f * (1f - t))); }
		else if (idle) { float ph = SweepAngle / MathHelper.TwoPi; if (ph < 0.09f) { float e = ph / 0.09f; Band(sb, r, e, hi * (0.32f * (1f - 0.4f * e))); } }
		Nine(sb, rim, r, cr, line * 0.4f);   // 統一細框
	}

	// 圓角方塊：小圖切九宮格貼上，圓角大小固定、中間拉伸
	private static void Nine(SpriteBatch sb, Texture2D t, Rectangle r, float corner, Color c)
	{
		const int s = 6, n = 24; int k = Math.Max(1, (int)MathF.Round(corner)); k = Math.Min(k, Math.Min(r.Width, r.Height) / 2);
		int[] xs = { r.X, r.X + k, r.Right - k, r.Right }, ys = { r.Y, r.Y + k, r.Bottom - k, r.Bottom }, us = { 0, s, n - s, n };
		for (int i = 0; i < 3; i++)
		{
			for (int j = 0; j < 3; j++)
			{
				var d = new Rectangle(xs[i], ys[j], xs[i + 1] - xs[i], ys[j + 1] - ys[j]); if (d.Width <= 0 || d.Height <= 0) { continue; }
				sb.Draw(t, d, new Rectangle(us[i], us[j], us[i + 1] - us[i], us[j + 1] - us[j]), c);
			}
		}
	}

	// 亮線：從左掃到右（e＝0～1 的位置），只畫在按鍵範圍裡
	private static void Band(SpriteBatch sb, Rectangle r, float e, Color c)
	{
		float bw = r.Width * 0.4f, bx = r.X + (-0.45f + 1.5f * e) * r.Width, a = Math.Max(bx, r.X), b = Math.Min(bx + bw, r.Right);
		if (b > a) { sb.Draw(band, new Rectangle((int)a, r.Y, (int)(b - a), r.Height), new Rectangle((int)((a - bx) / bw * 64f), 0, Math.Max(1, (int)((b - a) / bw * 64f)), 1), c); }
	}

	// 小圖：三角、掃描扇形、圓圈、實心圓、亮線漸層；全部用算的，不另外帶圖
	internal static void MakeTextures(GraphicsDevice device)
	{
		if (tri != null && !tri.IsDisposed) { return; }
		Texture2D Make(int w, int h, Func<float, float, float> alpha)
		{
			var d = new Color[w * h];
			for (int y = 0; y < h; y++) { for (int x = 0; x < w; x++) { d[y * w + x] = Color.White * MathHelper.Clamp(alpha(x + 0.5f, y + 0.5f), 0f, 1f); } }
			var t = new Texture2D(device, w, h); t.SetData(d); return t;
		}
		tri = Make(16, 16, (x, y) => MathHelper.Clamp((14f - x) * 0.5f - Math.Abs(y - 8f) + 0.5f, 0f, 1f) * MathHelper.Clamp(x, 0f, 1f));
		wedge = Make(64, 64, (x, y) =>
		{
			float dx = x - 32f, dy = y - 32f, r = MathF.Sqrt(dx * dx + dy * dy); if (r > 31f) { return 0f; }
			float a = MathF.Atan2(dy, dx), behind = (-a % MathHelper.TwoPi + MathHelper.TwoPi) % MathHelper.TwoPi;   // 前緣在 0 度，往後（逆時針）淡掉
			float f = MathHelper.Clamp(1f - behind / (MathHelper.Pi * 0.9f), 0f, 1f); return MathF.Pow(f, 1.6f) * MathHelper.Clamp(31f - r, 0f, 1f);
		});
		ring = Make(64, 64, (x, y) => { float r = new Vector2(x - 32f, y - 32f).Length(); return 1f - MathHelper.Clamp(Math.Abs(r - 29.5f) - 1.5f, 0f, 1f); });
		disc = Make(16, 16, (x, y) => MathHelper.Clamp(7.5f - new Vector2(x - 8f, y - 8f).Length(), 0f, 1f));
		band = Make(64, 1, (x, y) => MathF.Pow(x / 64f, 1.6f));
		float Rb(float x, float y) { float qx = Math.Max(Math.Abs(x - 12f) - 6f, 0f), qy = Math.Max(Math.Abs(y - 12f) - 6f, 0f); return MathF.Sqrt(qx * qx + qy * qy) - 6f; }   // 24×24、圓角 6 的方塊到邊的距離
		round = Make(24, 24, (x, y) => MathHelper.Clamp(0.5f - Rb(x, y), 0f, 1f));
		rim = Make(24, 24, (x, y) => MathHelper.Clamp(0.5f - Rb(x, y), 0f, 1f) - MathHelper.Clamp(0.5f - (Rb(x, y) + 2f), 0f, 1f));
	}
}
