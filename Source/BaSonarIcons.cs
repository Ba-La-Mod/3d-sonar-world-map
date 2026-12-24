using System;
using System.Collections.Generic;
using Ba.MainMenu;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 新聞站點的演出，和派系小圖示的處理（12-22；數值照網頁主檔的 NGLOW、NHIT、ES）
internal static partial class BaSonarMap
{
	// ───── 新聞裡的站點：每 10 秒演一次，跟跑馬燈捲到哪無關；跑馬燈講到它（文字在畫面中段）時另外圖示全亮、字牌展開 ─────
	// 一次演出：實心的光 1.3 秒沿立柱往上，撞上圖示 → 圖示變成標記的顏色、緩緩脹到 1.5 倍（原版的最大值）再縮回、輕輕左右各歪一次
	private const float NewsEvery = 10f, NewsShow = 3f, NewsRise = 1.3f;
	private static readonly double[] newsSlots = { 0, 5, 2.5, 7.5, 1.25, 6.25, 3.75, 8.75 };   // 好幾站同時在新聞裡：錯開，不會一起動
	private sealed class NewsLit { internal float V, Age = 99f; internal double T0; internal int Slot; internal bool On, Listed; }   // V＝亮起程度；T0＝第一次演出的時間；Age＝這一次演了幾秒（99＝沒在演）
	private static readonly Dictionary<Location, NewsLit> newsLit = new Dictionary<Location, NewsLit>();
	private static readonly List<Location> newsGone = new List<Location>(), newsAll = new List<Location>(), newsNow = new List<Location>(); private static double newsClock = -1;
	private static float NewsAmount(Location l) { if (newsLit.Count == 0 || !newsLit.TryGetValue(l, out NewsLit n)) { return 0f; } return n.V * n.V * (3f - 2f * n.V); }
	private static void FindNews(Map m)
	{
		newsAll.Clear(); newsNow.Clear();
		foreach (var n in m.mapNotifications) { if (n.RelatedLocation == null) { continue; } if (!newsAll.Contains(n.RelatedLocation)) { newsAll.Add(n.RelatedLocation); } if (n.IsCurrentlyVisible) { newsNow.Add(n.RelatedLocation); } }
		StepNews(newsAll, newsNow, Timing.TotalTime);
	}
	private static void StepNews(IList<Location> all, IList<Location> now, double clock)
	{
		float dt = newsClock < 0 ? 0f : (float)Math.Clamp(clock - newsClock, 0.0, 0.1); newsClock = clock;
		foreach (NewsLit n in newsLit.Values) { n.On = n.Listed = false; }
		foreach (Location l in all)
		{
			if (!newsLit.TryGetValue(l, out NewsLit n))
			{
				int slot = 0; for (bool used = true; used && slot < newsSlots.Length - 1;) { used = false; foreach (NewsLit o in newsLit.Values) { if (o.Slot == slot) { used = true; slot++; break; } } }
				newsLit[l] = n = new NewsLit { Slot = slot, T0 = clock + 3.0 + newsSlots[slot] };   // 等開機動畫演完
			}
			n.Listed = true;
		}
		if (newsLit.Count == 0) { return; }
		foreach (Location l in now) { if (newsLit.TryGetValue(l, out NewsLit n)) { n.On = true; } }
		newsGone.Clear();
		foreach (var (l, n) in newsLit)
		{
			float ph = clock < n.T0 ? 99f : (float)((clock - n.T0) % NewsEvery); n.Age = n.Listed && ph < NewsShow ? ph : 99f;
			n.V = MathHelper.Clamp(n.V + (n.On || n.Age < 99f ? dt / 0.35f : -dt / 0.7f), 0f, 1f); if (!n.Listed && n.V <= 0f) { newsGone.Add(l); }
		}
		foreach (Location l in newsGone) { newsLit.Remove(l); }
	}

	private static float Smooth(float v) { v = MathHelper.Clamp(v, 0f, 1f); return v * v * (3f - 2f * v); }
	// 圖示這一刻的樣子：放大倍數、歪的角度（弧度，正的是順時針）、往標記顏色靠多少
	private static (float scale, float tilt, float tint) NewsPose(Location l)
	{
		if (newsLit.Count == 0 || !newsLit.TryGetValue(l, out NewsLit n) || n.Age >= 99f) { return (1f, 0f, 0f); }
		return NewsPose(n.Age, NewsAmount(l));
	}
	private static (float scale, float tilt, float tint) NewsPose(float age, float fa)
	{
		float h = age - NewsRise, wu = h < 0f ? MathF.Pow(Math.Max(0f, (age - 0.6f) / 0.7f), 2f) : Math.Max(0f, 1f - h / 0.07f);   // 光快到之前先縮一點點
		if (h < 0f) { return (1f - 0.04f * wu * fa, 0f, 0f); }
		float grow = Smooth(h / 0.4f) * (1f - Smooth((h - 0.55f) / 0.95f));
		float sway = h > 1.4f ? 0f : MathF.Sin(h * MathHelper.TwoPi / 1.4f) * (1f - h / 1.4f);
		float tint = Math.Min(1f, h / 0.15f) * (h < 0.6f ? 1f : MathF.Exp(-(h - 0.6f) * 2.2f)) * 0.85f;
		return (1f + (0.5f * grow - 0.04f * wu) * fa, sway * 0.07f * fa, tint * fa);
	}

	// 往上跑的光：實心水滴（頭圓尾尖）＋貼身光邊。跟立柱、圖示用同一個投影，寬度跟著地圖縮放，不會錯位。畫在圖示底下
	private static Texture2D newsCore, newsHalo;
	private static Texture2D NewsTexture(GraphicsDevice d, Func<float, float, float> f)
	{
		const int w = 32, h = 128; var a = new Color[w * h];
		for (int y = 0; y < h; y++) { for (int x = 0; x < w; x++) { a[y * w + x] = Color.White * MathHelper.Clamp(f((x - 15.5f) / 15.5f, 1f - y / 127f), 0f, 1f); } }
		var t = new Texture2D(d, w, h); t.SetData(a); return t;
	}
	private static void EnsureNewsTextures(GraphicsDevice d)
	{
		if (newsCore != null && !newsCore.IsDisposed) { return; }
		newsCore = NewsTexture(d, (u, v) => MathHelper.Clamp((0.92f * MathF.Pow(v, 0.8f) * MathF.Sqrt(Math.Min(1f, (1f - v) * 7f)) - Math.Abs(u)) * 7f + 0.5f, 0f, 1f) * Math.Min(1f, v * 2.2f));
		newsHalo = NewsTexture(d, (u, v) => MathF.Pow(v, 1.3f) * Math.Min(1f, (1f - v) * 6f) * Math.Min(1f, 1.6f * MathF.Exp(-Math.Abs(u) * 4.8f)) * (1f - u * u * u * u));   // 照網頁實際量到的亮度（網頁整張圖還有一層泛光，這裡沒有，直接算進光邊）
	}
	// 光的頭和長度（高度單位跟 ground、top 一樣）：越跑越快，撞上後 0.22 秒內被吸進圖示
	private static (float head, float length) NewsBeam(float age, float ground, float top)
	{
		float u = Math.Min(1f, age / NewsRise), k = MathHelper.Clamp((age - NewsRise) / 0.22f, 0f, 1f), H = top - ground, up = H * u * u * (1.6f - 0.6f * u);
		return (ground + up, Math.Min(up, H * 0.42f) * (1f - k));
	}
	private static void DrawNewsBeam(ISpriteBatch sb, Location l, Vector2 real, float alpha)
	{
		if (newsCore == null || newsLit.Count == 0 || !newsLit.TryGetValue(l, out NewsLit n) || n.Age > 1.6f) { return; }
		float U = SonarView.W * view.PinScale, fa = NewsAmount(l) * alpha * Math.Min(1f, n.Age / NewsRise * 6f); if (fa <= 0.01f) { return; }
		var (head, len) = NewsBeam(n.Age, view.GroundAt(real) + 1f, view.TopH - 0.3f * U); if (len <= 0.03f * U) { return; }
		Color c = NewsColor(l), hot = Color.Lerp(c, Color.White, 0.32f);
		Beam(newsHalo, head + 0.05f * U, len * 1.12f, 0.72f, c * fa);
		Beam(newsCore, head, len, 0.13f, hot * fa);
		void Beam(Texture2D t, float hi, float ln, float wide, Color col)
		{
			Vector2 a = mapRectAt + view.Project(real, hi - ln), b = mapRectAt + view.Project(real, hi), d = b - a; float px = d.Length(); if (px < 0.5f) { return; }
			sb.Draw(t, (a + b) * 0.5f, null, col, MathF.Atan2(d.X, -d.Y), new Vector2(t.Width, t.Height) * 0.5f, new Vector2(wide * U * view.PixelsPerMap(real, hi) / t.Width, px / t.Height), SpriteEffects.None, 0f);
		}
	}
	private static Color NewsColor(Location l) => !marks.TryGetValue(l, out Mark mk) ? NearColor : mk.Kind == 2 ? mk.Tint : mk.Kind == 3 ? EventColor : AttackColor;   // 沒有標記的站：金色

	// ───── 派系小圖示：官方的黑邊太粗，削細；看得到的圖案調成跟傳送門一樣大（12-22：「派系黑邊太粗 改跟傳送們圖標大小依樣」） ─────
	// 開著地圖時自動處理每一個派系的圖（別的模組加的派系也一樣），一張圖只做一次；做不出來的照官方原圖畫
	private sealed class FactionIcon { internal Texture2D Tex; internal Vector2 Origin; internal float Size; internal bool Slim; }   // Size＝看得到的圖案最長邊（像素）；Slim＝上色的地方很少（例如聯盟的星星），背後有暗影
	private static readonly Dictionary<Sprite, FactionIcon> factionIcons = new Dictionary<Sprite, FactionIcon>();
	private const int IconSide = 256; private const float GateSeen = 39f / 48f;   // 傳送門的圖 48 格裡看得到 39 格
	private static bool EnsureFactionIcon(GraphicsDevice device, FactionPrefab f)   // 真的做了一張才回傳 true（一次更新最多做一張，不卡畫面）
	{
		Sprite s = f?.IconSmall ?? f?.Icon; if (s == null || factionIcons.ContainsKey(s)) { return false; }
		factionIcons[s] = null;
		try
		{
			if (s.Texture == null) { return true; }
			Rectangle src = s.SourceRect; if (src.Width < 8 || src.Height < 8 || src.Width > 200 || src.Height > 200) { return true; }
			Color[] raw = ReadSprite(device, s); if (ThinBorder(raw, src.Width, src.Height) is not (Color[] px, Rectangle seen)) { return true; }
			bool slim = IsSlim(px, seen); if (slim && ThinTo(raw, src.Width, src.Height, 3f) is (Color[] small, Rectangle at)) { px = Shade(small, at); seen = at; }   // 畫小一點，四周才放得下暗影
			var t = new Texture2D(device, IconSide, IconSide, true, SurfaceFormat.Color); int side = IconSide;
			for (int level = 0; level < t.LevelCount; level++)       // 縮小畫的時候要平順：自己算每一層縮圖
			{
				t.SetData(level, null, px, 0, side * side); if (side == 1) { break; }
				int half = side / 2; var next = new Color[half * half];
				for (int y = 0; y < half; y++) { for (int x = 0; x < half; x++) { Color a = px[2 * y * side + 2 * x], b = px[2 * y * side + 2 * x + 1], c = px[(2 * y + 1) * side + 2 * x], d = px[(2 * y + 1) * side + 2 * x + 1]; next[y * half + x] = Mix(a, 0.25f, b, 0.25f, c, 0.25f, d, 0.25f); } }
				px = next; side = half;
			}
			factionIcons[s] = new FactionIcon { Tex = t, Origin = new Vector2(seen.X + seen.Width * 0.5f, seen.Y + seen.Height * 0.5f), Size = Math.Max(seen.Width, seen.Height), Slim = slim };
		}
		catch (Exception e) { BaLog.LogError("派系圖示照官方原圖：" + e.Message); }
		return true;
	}
	// ───── 站點圖示的外形：航線、立柱停在圖示外緣，不伸進半透明的圖示裡 ─────
	// 每張圖往 72 個方向各伸到多遠（亮的部分的凸包；圖自帶的黑影不算；圖示畫出來的大小＝1）。每一種站點圖做一次，別的模組的圖也一樣；做不出來的當成圓形
	private static readonly Dictionary<Sprite, float[]> iconEdges = new Dictionary<Sprite, float[]>();
	private static Sprite StationSprite(Location l) => l.Type == null ? null : l.IsCriticallyRadiated() ? l.Type.RadiationSprite ?? l.Type.Sprite : l.Type.Sprite;
	private static bool EnsureIconEdge(GraphicsDevice device, Sprite s)   // 真的做了一張才回傳 true（一次更新最多做一張，不卡畫面）
	{
		if (s == null || iconEdges.ContainsKey(s)) { return false; }
		iconEdges[s] = null;
		try
		{
			if (s.Texture == null) { return true; }
			Rectangle src = s.SourceRect; if (src.Width < 4 || src.Height < 4 || src.Width > 1024 || src.Height > 1024) { return true; }
			iconEdges[s] = EdgeOf(ReadSprite(device, s), src.Width, src.Height, s.Origin, Math.Max(1f, Math.Max(s.size.X, s.size.Y)));
		}
		catch (Exception e) { BaLog.LogError("站點圖示外形照圓形算：" + e.Message); }
		return true;
	}
	private static float[] EdgeOf(Color[] px, int w, int h, Vector2 origin, float size)
	{
		var far = new float[72]; bool any = false; int step = Math.Max(1, Math.Max(w, h) / 96);
		for (int y = 0; y < h; y += step)
		{
			for (int x = 0; x < w; x += step)
			{
				Color c = px[y * w + x]; if (Math.Max(c.R, Math.Max(c.G, c.B)) * c.A < 60 * 255) { continue; }
				any = true; Vector2 p = (new Vector2(x + 0.5f, y + 0.5f) - origin) / size;
				for (int k = 0; k < 72; k++) { far[k] = Math.Max(far[k], p.X * edgeDir[k].X + p.Y * edgeDir[k].Y); }
			}
		}
		if (!any) { return null; }
		var r = new float[72];
		for (int f = 0; f < 72; f++)
		{
			float m = 0.75f; for (int k = 0; k < 72; k++) { float e = edgeDir[k].X * edgeDir[f].X + edgeDir[k].Y * edgeDir[f].Y; if (e > 0.05f) { m = Math.Min(m, far[k] / e); } }
			r[f] = m;
		}
		return r;
	}
	private static readonly Vector2[] edgeDir = EdgeDirs();
	private static Vector2[] EdgeDirs() { var d = new Vector2[72]; for (int k = 0; k < 72; k++) { d[k] = new Vector2(MathF.Cos(k * MathHelper.TwoPi / 72f), MathF.Sin(k * MathHelper.TwoPi / 72f)); } return d; }
	private static float EdgeAt(float[] edge, Vector2 d)   // 往 d 這個方向（畫面座標，y 往下），圖示伸到多遠
	{
		if (edge == null) { return 0.5f; }
		float f = MathF.Atan2(d.Y, d.X) / MathHelper.TwoPi * 72f; if (f < 0f) { f += 72f; }
		int i = (int)f; float t = f - i; return MathHelper.Lerp(edge[i % 72], edge[(i + 1) % 72], t);
	}
	// 站點圖示現在畫在哪、多大（像素）；沒畫出來的回傳 false
	private static bool IconBox(Location l, out Vector2 at, out float px, out float gap, out float[] edge)
	{
		Vector2 real = D(l); float bn = view.BornAt(real), K = view.PinScale, unit = SonarView.W * view.PixelsPerMap(real, view.TopH);
		at = view.Project(real, view.TopH + 0.1f * SonarView.W * K); px = IconUnits(l, bn) * unit * NewsPose(l).scale; gap = 0.06f * K * unit; edge = null;
		if (bn <= 0f || px <= 0f || view.EdgeAt(real) <= 0f) { return false; }
		if (StationSprite(l) is Sprite s) { iconEdges.TryGetValue(s, out edge); }
		return true;
	}
	// 航線從站點 l 出發，走到比例多少才離開 l 的圖示（照畫面上看到的樣子算，鏡頭轉動也對）；back＝這條航線的終點是 l
	private static float RouteCut(Location l, Vector2[] path, bool back)
	{
		if (!IconBox(l, out Vector2 at, out float px, out float gap, out float[] edge)) { return 0f; }
		bool In(float t) { Vector2 d = view.Project(SonarView.PathAt(path, back ? 1f - t : t), view.TopH) - at; return d.Length() < EdgeAt(edge, d) * px + gap; }
		if (In(0.5f)) { return 0.5f; }
		float lo = 0f, hi = 0.5f; for (int n = 0; n < 8; n++) { float m = (lo + hi) * 0.5f; if (In(m)) { lo = m; } else { hi = m; } }
		return hi;
	}
	// 立柱頂端的高度：停在圖示下緣
	private static float PostTop(Location l)
	{
		if (!IconBox(l, out _, out float px, out float gap, out float[] edge)) { return 0f; }
		float down = EdgeAt(edge, Vector2.UnitY) * px + gap, per = view.PixelsPerMap(D(l), view.TopH) * Math.Max(0.2f, MathF.Cos(view.Pitch));
		return Math.Max(1f, view.TopH + 0.1f * SonarView.W * view.PinScale - down / per);
	}

	private static void DisposeIcons()
	{
		iconEdges.Clear();
		foreach (FactionIcon i in factionIcons.Values) { i?.Tex?.Dispose(); }
		factionIcons.Clear(); newsCore?.Dispose(); newsHalo?.Dispose(); newsCore = newsHalo = null;
	}

	// 放大到 256 見方，從外面往內削：離彩色超過 1.6 格（以 50 格的圖算）、而且跟外面連著的黑邊拿掉；圖案裡面的黑線留著
	private static (Color[], Rectangle)? ThinBorder(Color[] src, int w, int h) => ThinTo(src, w, h, 4f);
	private static (Color[], Rectangle)? ThinTo(Color[] src, int w, int h, float most)   // most＝最多放大幾倍
	{
		const int N = IconSide; int big = Math.Max(w, h); float U = Math.Min(most, (N - 12f) / big), R = 1.6f / 50f * big * U; int ox = (int)((N - w * U) * 0.5f), oy = (int)((N - h * U) * 0.5f);
		var px = new Color[N * N]; var ink = new bool[N * N]; bool any = false; var before = new[] { N, N, -1, -1 };
		Color At(int x, int y) => x < 0 || y < 0 || x >= w || y >= h ? Color.Transparent : src[y * w + x];
		for (int y = 0; y < N; y++)
		{
			for (int x = 0; x < N; x++)
			{
				float fx = (x + 0.5f - ox) / U - 0.5f, fy = (y + 0.5f - oy) / U - 0.5f; if (fx <= -1f || fy <= -1f || fx >= w || fy >= h) { continue; }
				int ix = (int)MathF.Floor(fx), iy = (int)MathF.Floor(fy); float tx = fx - ix, ty = fy - iy;
				Color c = Mix(At(ix, iy), (1f - tx) * (1f - ty), At(ix + 1, iy), tx * (1f - ty), At(ix, iy + 1), (1f - tx) * ty, At(ix + 1, iy + 1), tx * ty); int i = y * N + x;
				px[i] = c; if (Math.Max(c.R, Math.Max(c.G, c.B)) * c.A > 85 * 255) { ink[i] = any = true; } if (c.A > 40) { Grow(before, x, y); }
			}
		}
		if (!any || before[2] < 0) { return null; }
		// 每一格離最近的彩色多遠（只需要算到黑邊的厚度，再遠都一樣要拿掉）
		int reach = (int)MathF.Ceiling(R + U) + 1; var row = new float[N * N]; var dist = new float[N * N];
		for (int y = 0; y < N; y++)
		{
			float d = 1e4f; for (int x = 0; x < N; x++) { d = ink[y * N + x] ? 0f : d + 1f; row[y * N + x] = d; }
			d = 1e4f; for (int x = N - 1; x >= 0; x--) { d = ink[y * N + x] ? 0f : d + 1f; row[y * N + x] = Math.Min(row[y * N + x], d); }
		}
		for (int y = 0; y < N; y++) { for (int x = 0; x < N; x++) { float m = 1e8f; for (int k = Math.Max(0, y - reach); k <= Math.Min(N - 1, y + reach); k++) { float r = row[k * N + x]; m = Math.Min(m, r * r + (k - y) * (k - y)); } dist[y * N + x] = MathF.Sqrt(m); } }
		var outside = new bool[N * N]; var todo = new Stack<int>();
		void Visit(int x, int y) { if (x < 0 || y < 0 || x >= N || y >= N) { return; } int i = y * N + x; if (outside[i] || dist[i] <= R) { return; } outside[i] = true; todo.Push(i); }
		for (int k = 0; k < N; k++) { Visit(k, 0); Visit(k, N - 1); Visit(0, k); Visit(N - 1, k); }
		while (todo.Count > 0) { int i = todo.Pop(), x = i % N, y = i / N; Visit(x + 1, y); Visit(x - 1, y); Visit(x, y + 1); Visit(x, y - 1); }
		var thin = new Color[N * N]; var after = new[] { N, N, -1, -1 };
		for (int i = 0; i < thin.Length; i++) { Color c = px[i]; if (outside[i]) { c *= MathHelper.Clamp((R - dist[i]) / (U * 0.6f) + 1f, 0f, 1f); } thin[i] = c; if (c.A > 40) { Grow(after, i % N, i / N); } }
		// 整張都很暗的圖（削完剩不到六成大）：不是黑邊，照原圖
		bool keep = after[2] < 0 || Math.Max(after[2] - after[0], after[3] - after[1]) < 0.6f * Math.Max(before[2] - before[0], before[3] - before[1]);
		int[] b = keep ? before : after; return (keep ? px : thin, new Rectangle(b[0], b[1], b[2] - b[0] + 1, b[3] - b[1] + 1));
	}
	// 上色的地方不到圖案大小的五分之一（聯盟的星星 0.14；分離派拳頭 0.41、後裔 0.32，教會和小丑的大徽章約 0.24）：在深色地形上很難看到
	private static bool IsSlim(Color[] px, Rectangle seen)
	{
		int ink = 0, side = Math.Max(seen.Width, seen.Height); foreach (Color c in px) { if (Math.Max(c.R, Math.Max(c.G, c.B)) * c.A > 85 * 255) { ink++; } }
		return ink < 0.2f * side * side;
	}
	// 圖案背後加一層照著形狀的柔和暗影，把後面的地形壓暗；圖案和顏色照官方不動（12-23 選的；網頁 ES.coalition 同一個算法）
	private static Color[] Shade(Color[] px, Rectangle seen)
	{
		const int N = IconSide; var clear = new float[N * N]; Array.Fill(clear, 1f); float far = 0.3f / GateSeen * Math.Max(seen.Width, seen.Height);
		for (int ring = 1; ring <= 3; ring++)
		{
			float dark = 0.1f * (1f - 0.27f * (ring - 1)) / 255f;
			for (int k = 0; k < 16; k++)
			{
				float a = (k + 0.5f * (ring % 2)) * MathHelper.TwoPi / 16f; int dx = (int)MathF.Round(MathF.Cos(a) * far * ring / 3f), dy = (int)MathF.Round(MathF.Sin(a) * far * ring / 3f);
				for (int y = Math.Max(0, dy); y < Math.Min(N, N + dy); y++) { for (int x = Math.Max(0, dx); x < Math.Min(N, N + dx); x++) { byte v = px[(y - dy) * N + x - dx].A; if (v > 0) { clear[y * N + x] *= 1f - dark * v; } } }
			}
		}
		var r = new Color[N * N];
		for (int i = 0; i < r.Length; i++) { Color c = px[i]; float s = c.A / 255f, a = s + (1f - s) * (1f - clear[i]), k = a > 0f ? s / a : 0f; r[i] = new Color((int)(c.R * k + 0.5f), (int)(c.G * k + 0.5f), (int)(c.B * k + 0.5f), (int)(a * 255f + 0.5f)); }
		return r;
	}
	// 四個顏色照比例混合。遊戲的貼圖是一般透明度（沒有預乘），要照不透明的程度加權，不然邊緣會混進透明處的黑色
	private static Color Mix(Color a, float wa, Color b, float wb, Color c, float wc, Color d, float wd)
	{
		wa *= a.A; wb *= b.A; wc *= c.A; wd *= d.A; float s = wa + wb + wc + wd; if (s < 0.5f) { return new Color(0, 0, 0, 0); }
		return new Color((int)((a.R * wa + b.R * wb + c.R * wc + d.R * wd) / s + 0.5f), (int)((a.G * wa + b.G * wb + c.G * wc + d.G * wd) / s + 0.5f), (int)((a.B * wa + b.B * wb + c.B * wc + d.B * wd) / s + 0.5f), (int)(s + 0.5f));
	}
	private static void Grow(int[] b, int x, int y) { b[0] = Math.Min(b[0], x); b[1] = Math.Min(b[1], y); b[2] = Math.Max(b[2], x); b[3] = Math.Max(b[3], y); }

	// 把一張官方圖的像素讀出來。遊戲預設會壓縮貼圖（DXT5），這種格式不能直接讀成顏色：先用顯示卡畫到一張普通畫布上再讀
	private static Color[] ReadSprite(GraphicsDevice device, Sprite s)
	{
		Rectangle src = s.SourceRect; var d = new Color[src.Width * src.Height];
		if (s.Texture.Format == SurfaceFormat.Color) { s.Texture.GetData(0, src, d, 0, d.Length); return d; }
		RenderTargetBinding[] old = device.GetRenderTargets(); Rectangle scissor = device.ScissorRectangle;
		using var copy = new RenderTarget2D(device, src.Width, src.Height, false, SurfaceFormat.Color, DepthFormat.None);
		using var batch = new SpriteBatch(device);
		try
		{
			device.SetRenderTarget(copy); device.Clear(Color.Transparent);
			batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque, SamplerState.PointClamp, DepthStencilState.None, RasterizerState.CullNone);
			batch.Draw(s.Texture, new Rectangle(0, 0, src.Width, src.Height), src, Color.White); batch.End();
		}
		finally { if (old.Length == 0) { device.SetRenderTarget(null); } else { device.SetRenderTargets(old); } device.ScissorRectangle = scissor; }
		copy.GetData(d); return d;
	}
}
