using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Ba.SonarMap;

// 照網頁的圓桌站點排法（MAPF＋FIT）：官方細長地圖沿著一條中線鋪在圓桌上，再讓每一站微調，使「圖示之間的距離＝實際航程」。
// 中線有六種走法（S 形、螺旋進、螺旋出、環形、U 形、圓弧 S），每種可以左右相反、轉任意角度；照戰役地圖的種子挑，同一場戰役永遠一樣。
// 只改畫面上的位置；存檔、航程、官方判斷都照原版座標。同一張地圖每次結果一樣（不用亂數）。
// 桌面座標＝網頁座標（官方/60，距離 ×2）×W，再平移到 (0,0)～(Size,Size) 的正方形裡，圓心在正中間。
// 12-23 重做：以前只靠一條公式折，轉彎內側的站點會黏成一團、外側被拉得很長。現在分兩步：
//   ① 打底（At）：只鋪站點真的用到的那一段，段與段之間留空，彎道裡照面積把站點往外攤。
//   ② 微調（Fit）：航線像彈簧，拉到跟官方一樣長（差 3% 以內不拉）；站點互相讓開、不壓到別條航線；每一步都檢查，會交叉就退回。留空就是給這一步用的餘裕。
internal sealed class SnakeLayout
{
	internal const int Forms = 6;                                // 0 S 形、1 螺旋（桌緣繞進圓心）、2 螺旋（圓心繞出來）、3 環形、4 U 形、5 圓弧 S
	private const int Turn = 47, Straight = 40, Smooth = 240;
	private const float Core = 0.5f, Coil = 0.35f, Mouth = 0.8f, Hook = 1.2f;   // 螺旋最裡面離圓心多遠、圈與圈之間的留空、環形的缺口（都是帶寬的比例）；圓弧 S 兩頭各沿桌緣走多少（弧度）
	private readonly int form, folds; private readonly bool flip; private readonly float angle; private readonly float[] curl;   // curl＝中線每一點的彎曲半徑（半個帶寬＝1），只有整條都是彎的走法才用
	private const float LS = 2f, Gap = 0.35f, Spread = 0.6f, Ease = 0.6f, Edge = 0.9f;   // 段與段之間多留的寬度（帶寬的比例）、彎道往外攤的程度（1＝每一圈站點密度完全一樣）、直線段多長開始過渡（帶寬的比例）、站點最多到帶子邊緣的幾成
	private readonly float x0, x1, hh, band, pitch, unit;
	private readonly Vector2[] path; private readonly float[] arc; private readonly Vector2[] normal; private readonly (float a, float b, float side)[] bends;
	private readonly Vector2[] first, placed; private readonly Vector2 middle;   // 每一站打底的位置、微調後的位置（圓心在 middle）
	internal readonly float R, Size, MapWidth;                    // 桌面座標：所有站點的外接半徑（網頁單位，含一點邊）、正方形邊長、官方地圖寬
	internal Vector2 Center => new Vector2(R + 1f, R + 1f) * unit;
	internal int Count => placed.Length;
	internal Vector2 Placed(int i) => Table(placed[i]);           // 第 i 站的桌面位置
	private Vector2 Table(Vector2 p) => new Vector2(p.X - middle.X + R + 1f, p.Y - middle.Y + R + 1f) * unit;

	internal SnakeLayout(float mapWidth, float mapHeight, float unitSize) : this(mapWidth, mapHeight, unitSize, null, null) { }
	// 每種走法最短也要多長才鋪得開（地圖長度是高度的幾倍）。原版大地圖約 10 倍，六種都行；把地圖加高的模組（三倍高＝3.2 倍）鋪 S 形、環形、圓弧 S 會疊在一起或被拉長
	private static readonly float[] Least = { 4.3f, 2f, 2f, 5.8f, 2.2f, 5.8f };
	// 照種子挑走法，鋪不下的不挑。自己算雜湊：string.GetHashCode 每次開遊戲都不一樣
	internal static (int form, bool flip, float angle) Pick(string seed, float length = 1f, float height = 0f)
	{
		uint h = 2166136261; foreach (char c in seed ?? "") { h = (h ^ c) * 16777619; }
		h ^= h >> 16; h *= 0x85EBCA6B; h ^= h >> 13; h *= 0xC2B2AE35; h ^= h >> 16;
		var fit = new List<int>(); for (int k = 0; k < Forms; k++) { if (length >= Least[k] * height) { fit.Add(k); } }
		return (fit.Count > 0 ? fit[(int)(h % (uint)fit.Count)] : 1, (h >> 8 & 1) != 0, (h >> 16 & 1023) / 1024f * MathF.PI * 2f);
	}
	// stations＝每一站的官方座標、links＝航線兩端是第幾站
	internal SnakeLayout(float mapWidth, float mapHeight, float unitSize, Vector2[] stations, (int a, int b)[] links, (int form, bool flip, float angle) shape = default)
	{
		(form, flip, angle) = shape; folds = form == 4 ? 2 : 3; bool curved = form is 1 or 2 or 3 or 5;
		stations ??= Array.Empty<Vector2>(); links ??= Array.Empty<(int, int)>();
		MapWidth = Math.Max(1f, mapWidth); unit = unitSize; float minX = float.MaxValue, maxX = 0f; foreach (Vector2 s in stations) { minX = Math.Min(minX, s.X); maxX = Math.Max(maxX, s.X); }
		if (maxX - minX < MapWidth * 0.2f) { minX = 0f; maxX = MapWidth; }
		x0 = minX / 60f; x1 = maxX / 60f; hh = Math.Max(1f, mapHeight) / 2f / 60f; band = hh * 2f * LS; pitch = band * (1f + Gap);
		float len = (x1 - x0) * LS, lo = band * 0.5f * Edge + (curved ? band * 1.05f : pitch * 0.5f), hi = 800f;
		for (int i = 0; i < 40; i++) { float mid = (lo + hi) * 0.5f; if (Arc(Path(mid, out _))[^1] < len) { lo = mid; } else { hi = mid; } }   // 找長度剛好的大小
		path = Path(hi, out int[] fold).ToArray(); arc = Arc(path);
		normal = new Vector2[path.Length];
		for (int k = 0; k < path.Length; k++)
		{
			Vector2 a = path[Math.Max(0, k - 1)], b = path[Math.Min(path.Length - 1, k + 1)], t = b - a; float l = t.Length(); if (l < 1e-6f) { l = 1f; }
			normal[k] = new Vector2(-t.Y / l, t.X / l) * (flip ? -1f : 1f);   // 每點的法線（前後平均），中間平滑內插；左右相反時整條帶子跟著鏡射
		}
		if (curved)
		{
			// 整條都是彎的：每一點各有自己的彎曲半徑；圓弧 S 在圓心換邊，分成兩個彎
			curl = new float[path.Length]; int last = path.Length - 1, half = form == 5 ? last / 2 : last;
			for (int k = 0; k <= last; k++)
			{
				int i = Math.Clamp(k, 4, last - 4); if (form == 5) { i = k <= half ? Math.Min(i, half - 4) : Math.Max(i, half + 4); }
				Vector2 a = path[i] - path[i - 4], b = path[i + 4] - path[i], c = path[i + 4] - path[i - 4]; float area = Math.Abs(a.X * b.Y - a.Y * b.X);   // 三點定圓
				curl[k] = MathHelper.Clamp(a.Length() * b.Length() * c.Length() / Math.Max(2f * area, 1e-6f) / (band * 0.5f), 1.02f, 50f);
			}
			float Inside(int k) => Vector2.Dot(path[k - 4] + path[k + 4] - path[k] * 2f, normal[k]) > 0f ? 1f : -1f;
			bends = form == 5 ? new[] { (0f, arc[half], Inside(half / 2)), (arc[half], arc[last], Inside((half + last) / 2)) } : new[] { (0f, arc[last], Inside(half / 2)) };
		}
		else
		{
			bends = new (float, float, float)[folds - 1];
			for (int j = 1; j < folds; j++)
			{
				int p = Array.IndexOf(fold, j) - 1, q = Array.LastIndexOf(fold, j) + 1, m = (p + q) / 2;
				bends[j - 1] = (arc[p], arc[q], Vector2.Dot((path[p] + path[q]) * 0.5f - path[m], normal[m]) > 0f ? 1f : -1f);   // 內側在法線的哪一邊
			}
		}
		first = new Vector2[stations.Length]; for (int i = 0; i < first.Length; i++) { first[i] = Base(stations[i]); }
		placed = Fit(first, stations, links);
		Bend(stations, links);
		// 圓心＝站點外接圓的圓心
		var rim = new List<Vector2>(placed); if (rim.Count < 3) { rim.Clear(); for (int k = 0; k <= 200; k++) { rim.Add(At(arc[^1] * k / 200f, -Edge)); rim.Add(At(arc[^1] * k / 200f, Edge)); } }
		Vector2 min = rim[0], max = rim[0]; foreach (Vector2 p in rim) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
		middle = (min + max) * 0.5f; float far = 0f;
		for (int i = 0; i < 1500; i++) { Vector2 w = middle; far = 0f; foreach (Vector2 p in rim) { float d = Vector2.Distance(p, middle); if (d > far) { far = d; w = p; } } if (i < 1499) { middle += (w - middle) * (0.02f / (1f + i * 0.02f)); } }
		R = far + 1.5f; Size = (2f * R + 2f) * unit;
	}

	// ───── 航線的弧度 ─────
	// 順著走向彎：轉角的航線彎、直的那幾段幾乎不彎。弧度很淺（線只長一點點，圖示距離仍然等於航程）；會碰到別條航線或站點就一直減半，減到不碰為止
	private const float Bow = 1f, BowMost = 0.10f;   // 弧高＝自然彎度的幾倍、最多是線長的幾成
	private readonly Dictionary<(Vector2, Vector2), float> bow = new Dictionary<(Vector2, Vector2), float>();
	// a、b＝兩端的桌面位置，va、vb＝兩端的官方座標；t＝0～1
	internal Vector2 Curve(Vector2 a, Vector2 b, Vector2 va, Vector2 vb, float t)
	{
		float h = bow.TryGetValue((va, vb), out float x) ? x : bow.TryGetValue((vb, va), out float y) ? -y : 0f; Vector2 d = b - a;
		return a + d * t + new Vector2(-d.Y, d.X) * (4f * h * t * (1f - t));
	}
	private void Bend(Vector2[] stations, (int a, int b)[] links)
	{
		const int Cut = 47; var use = new List<(int a, int b)>(); foreach (var l in links) { if (l.a >= 0 && l.b >= 0 && l.a < placed.Length && l.b < placed.Length && l.a != l.b) { use.Add(l); } }
		int m = use.Count; if (m == 0) { return; }
		var h = new float[m]; var line = new Vector2[m][];
		Vector2[] Draw(int e, float bend) { Vector2 p = placed[use[e].a], d = placed[use[e].b] - p, n = new Vector2(-d.Y, d.X); var r = new Vector2[Cut + 1]; for (int k = 0; k <= Cut; k++) { float t = k / (float)Cut; r[k] = p + d * t + n * (4f * bend * t * (1f - t)); } return r; }
		static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d) { static float O(Vector2 p, Vector2 q, Vector2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X); return O(a, b, c) * O(a, b, d) < 0f && O(c, d, a) * O(c, d, b) < 0f; }
		static float Gap(Vector2 p, Vector2[] l) { float best = float.MaxValue; for (int k = 0; k < l.Length - 1; k++) { Vector2 ab = l[k + 1] - l[k]; float t = MathHelper.Clamp(Vector2.Dot(p - l[k], ab) / Math.Max(ab.LengthSquared(), 1e-9f), 0f, 1f); best = Math.Min(best, Vector2.DistanceSquared(p, l[k] + ab * t)); } return MathF.Sqrt(best); }
		static (Vector2, Vector2) Box(Vector2[] l) { Vector2 lo = l[0], hi = l[0]; foreach (Vector2 p in l) { lo = Vector2.Min(lo, p); hi = Vector2.Max(hi, p); } return (lo, hi); }
		var box = new (Vector2 lo, Vector2 hi)[m]; for (int e = 0; e < m; e++) { line[e] = Draw(e, 0f); box[e] = Box(line[e]); }
		for (int e = 0; e < m; e++)
		{
			var (a, b) = use[e]; Vector2 p = Base(stations[a]), q = Base(stations[b]), d = q - p; float len2 = d.LengthSquared(); if (len2 < 1e-4f) { continue; }
			float want = MathHelper.Clamp(Vector2.Dot(Base((stations[a] + stations[b]) * 0.5f) - (p + q) * 0.5f, new Vector2(-d.Y, d.X)) / len2 * Bow, -BowMost, BowMost); if (Math.Abs(want) < 0.004f) { continue; }
			Vector2[] flat = line[e]; bool ok = false;
			for (int k = 0; k < 4 && !ok; k++, want *= ok ? 1f : 0.5f)
			{
				Vector2[] arc = Draw(e, want); ok = true; var (lo, hi) = Box(arc);
				for (int s = 0; s < placed.Length && ok; s++) { if (s != a && s != b) { float g = Gap(placed[s], arc); ok = g >= 1.9f || g >= Gap(placed[s], flat) - 0.02f; } }
				for (int f = 0; f < m && ok; f++)
				{
					if (f == e || box[f].lo.X > hi.X || box[f].hi.X < lo.X || box[f].lo.Y > hi.Y || box[f].hi.Y < lo.Y) { continue; }
					for (int i = 0; i < Cut && ok; i++)
					{
						Vector2 u = Vector2.Min(arc[i], arc[i + 1]), v = Vector2.Max(arc[i], arc[i + 1]); if (box[f].lo.X > v.X || box[f].hi.X < u.X || box[f].lo.Y > v.Y || box[f].hi.Y < u.Y) { continue; }
						for (int j = 0; j < Cut && ok; j++) { if (Cross(arc[i], arc[i + 1], line[f][j], line[f][j + 1])) { ok = false; } }
					}
				}
				if (ok) { line[e] = arc; box[e] = (lo, hi); h[e] = want; break; }
			}
			if (h[e] != 0f) { bow[(stations[a], stations[b])] = h[e]; }
		}
	}

	// ───── ② 微調 ─────
	private const float Near = 4.6f, Clear = 2.4f, Slack = 0.03f, Reach = 3f;   // 沒有航線相連的站至少隔多遠、站點離別條航線多遠、航程差幾成以內不拉（都是網頁單位）；Reach＝附近清單多抓的範圍
	private const int Rounds = 600;
	private static Vector2[] Fit(Vector2[] start, Vector2[] stations, (int a, int b)[] all)
	{
		int n = start.Length; var P = (Vector2[])start.Clone(); if (n < 3) { return P; }
		var links = new List<(int a, int b)>(); var L = new List<float>(); var seen = new HashSet<long>(); var degree = new int[n]; var tied = new HashSet<long>();
		static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
		foreach (var (a, b) in all)
		{
			if (a < 0 || b < 0 || a >= n || b >= n || a == b || !seen.Add(Key(a, b))) { continue; }
			links.Add((a, b)); L.Add(Math.Max(0.5f, Vector2.Distance(stations[a], stations[b]) / 60f * LS)); degree[a]++; degree[b]++; tied.Add(Key(a, b));
		}
		int m = links.Count; var F = new Vector2[n]; var N = new Vector2[n]; var bad = new bool[n];
		var pairs = new List<(int, int)>(); var walls = new List<(int s, int e)>(); var cuts = new List<(int, int)>(); float moved = float.MaxValue;
		static bool Cross(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
		{
			static float O(Vector2 p, Vector2 q, Vector2 r) => (q.X - p.X) * (r.Y - p.Y) - (q.Y - p.Y) * (r.X - p.X);
			return O(a, b, c) * O(a, b, d) < 0f && O(c, d, a) * O(c, d, b) < 0f;
		}
		static float ToLine(Vector2 p, Vector2 a, Vector2 b, out Vector2 away) { Vector2 ab = b - a; float t = MathHelper.Clamp(Vector2.Dot(p - a, ab) / Math.Max(ab.LengthSquared(), 1e-9f), 0f, 1f); away = p - (a + ab * t); return away.Length(); }
		var clock = System.Diagnostics.Stopwatch.StartNew();
		for (int it = 0; it < Rounds; it++)
		{
			if ((it & 15) == 0 && clock.ElapsedMilliseconds > 500) { break; }   // 平常 40 毫秒內算完；怪地圖（航線亂連）算太久就用目前的結果
			if (moved * 2f > Reach)                                     // 附近清單：走遠了才重抓
			{
				moved = 0f; pairs.Clear(); walls.Clear(); cuts.Clear();
				for (int i = 0; i < n; i++) { for (int j = i + 1; j < n; j++) { if (Vector2.DistanceSquared(P[i], P[j]) < (Near + Reach) * (Near + Reach) && !tied.Contains(Key(i, j))) { pairs.Add((i, j)); } } }
				for (int e = 0; e < m; e++)
				{
					var (a, b) = links[e]; for (int s = 0; s < n; s++) { if (s != a && s != b && ToLine(P[s], P[a], P[b], out _) < Clear + Reach) { walls.Add((s, e)); } }
					Vector2 lo = Vector2.Min(P[a], P[b]) - new Vector2(Reach), hi = Vector2.Max(P[a], P[b]) + new Vector2(Reach);
					for (int g = e + 1; g < m; g++)
					{
						var (c, d) = links[g]; if (a == c || a == d || b == c || b == d) { continue; }
						Vector2 l2 = Vector2.Min(P[c], P[d]), h2 = Vector2.Max(P[c], P[d]); if (l2.X <= hi.X && h2.X >= lo.X && l2.Y <= hi.Y && h2.Y >= lo.Y && !Cross(P[a], P[b], P[c], P[d])) { cuts.Add((e, g)); }   // 本來就交叉的（官方地圖沒有，別的模組可能有）不管
					}
				}
			}
			float hold = 0.004f + 0.03f * Math.Max(0f, 1f - it / (Rounds * 0.7f));   // 一開始拉住打底的位置，慢慢放掉
			Array.Clear(F, 0, n);
			for (int e = 0; e < m; e++)
			{
				var (a, b) = links[e]; Vector2 d = P[b] - P[a]; float l = Math.Max(d.Length(), 1e-6f), off = l - L[e]; off = Math.Sign(off) * Math.Max(Math.Abs(off) - Slack * L[e], 0f); if (off == 0f) { continue; }
				d *= off / l * 0.5f; F[a] += d / (degree[a] * 0.6f); F[b] -= d / (degree[b] * 0.6f);
			}
			foreach (var (i, j) in pairs) { Vector2 d = P[i] - P[j]; float r = Math.Max(d.Length(), 1e-6f); if (r >= Near) { continue; } d *= (Near - r) / r * 0.25f; F[i] += d; F[j] -= d; }
			foreach (var (s, e) in walls) { var (a, b) = links[e]; float q = Math.Max(ToLine(P[s], P[a], P[b], out Vector2 d), 1e-6f); if (q >= Clear) { continue; } d *= (Clear - q) / q * 0.25f; F[s] += d; F[a] -= d * 0.5f; F[b] -= d * 0.5f; }
			float most = 0f;
			for (int i = 0; i < n; i++) { Vector2 v = F[i] + (start[i] - P[i]) * hold; float l = v.Length(); if (l > 0.6f) { v *= 0.6f / l; l = 0.6f; } most = Math.Max(most, l * 0.7f); N[i] = P[i] + v * 0.7f; }
			bool clean = false;
			for (int k = 0; k < 6 && !clean; k++)                       // 會讓航線交叉的那幾站，這一步不動
			{
				clean = true; Array.Clear(bad, 0, n);
				foreach (var (e, g) in cuts) { var (a, b) = links[e]; var (c, d) = links[g]; if (Cross(N[a], N[b], N[c], N[d])) { bad[a] = bad[b] = bad[c] = bad[d] = true; clean = false; } }
				if (!clean) { for (int i = 0; i < n; i++) { if (bad[i]) { N[i] = P[i]; } } }
			}
			if (!clean) { foreach (var (e, g) in cuts) { var (a, b) = links[e]; var (c, d) = links[g]; if (Cross(N[a], N[b], N[c], N[d])) { Array.Copy(P, N, n); break; } } }
			(P, N) = (N, P); moved += most; if (most < 0.002f) { break; }
		}
		return P;
	}
	// 站點以外的地方（鏡頭、潛艇標記）跟著附近的站一起挪：越近的站影響越大
	private static Vector2 Shift(Vector2 p, Vector2[] from, Vector2[] a, Vector2[] b)
	{
		Vector2 s = Vector2.Zero; float w = 0f; for (int i = 0; i < from.Length; i++) { float d = Vector2.DistanceSquared(p, from[i]) + 1e-3f, k = 1f / (d * d); w += k; s += (b[i] - a[i]) * k; }
		return w > 0f ? s / w : Vector2.Zero;
	}

	// ───── ① 打底 ─────
	// 中線（圓心在原點）。S 和 U：幾段直線加半圓，彎頂和兩側的外角都剛好碰到半徑 r 的圓；其他走法：整條曲線
	private List<Vector2> Path(float r, out int[] fold)
	{
		int[] tag = null; List<Vector2> p = form is 1 or 2 or 3 or 5 ? Round(r) : Folded(r, out tag); fold = tag;
		float c = MathF.Cos(angle), s = MathF.Sin(angle); for (int k = 0; k < p.Count; k++) { float x = flip ? -p[k].X : p[k].X, y = p[k].Y; p[k] = new Vector2(x * c - y * s, x * s + y * c); }
		return p;
	}
	private List<Vector2> Round(float r)
	{
		var p = new List<Vector2>(Smooth + 1); float a = r - band * 0.5f * Edge, coil = band * (1f + Coil), gap = band * Mouth / a, turn = form == 3 ? MathF.PI * 2f - gap : (a - Core * band) / coil * MathF.PI * 2f;
		for (int k = 0; k <= Smooth; k++)
		{
			float t = k / (float)Smooth;
			if (form == 5)                                                  // 太極圖中間那條線：沿桌緣 → 半圈到圓心 → 反向半圈到對面 → 沿桌緣
			{
				float half = Hook + MathF.PI * 0.5f, s = Math.Min(t, 1f - t) * 2f * half, g = t <= 0.5f ? 1f : -1f; Vector2 q;
				if (s < Hook) { float w = s - Hook; q = new Vector2(a * MathF.Sin(w), a * MathF.Cos(w)); } else { float w = (s - Hook) * 2f; q = new Vector2(a * 0.5f * MathF.Sin(w), a * 0.5f + a * 0.5f * MathF.Cos(w)); }
				p.Add(q * g); continue;
			}
			float v = turn * t, d = form == 3 ? a : a - coil * v / (MathF.PI * 2f); if (form == 3) { v += gap * 0.5f; }
			p.Add(new Vector2(d * MathF.Sin(v), d * MathF.Cos(v)));
		}
		if (form == 2) { p.Reverse(); }
		return p;
	}
	private List<Vector2> Folded(float r, out int[] fold)
	{
		var pts = new List<Vector2>(); var tag = new List<int>(); float rr = pitch * 0.5f, m = band * 0.5f * Edge, top = r - rr - m, side = pitch * (folds - 1) / 2f + m, h = MathF.Sqrt(Math.Max(0f, r * r - side * side));
		for (int k = 0; k < folds; k++)
		{
			float x = pitch * (k - (folds - 1) / 2f), a = k == 0 ? h : pts[^1].Y, b = k == folds - 1 ? (k % 2 == 0 ? -h : h) : k % 2 == 0 ? -top : top;
			if (k > 0)
			{
				Vector2 p = pts[^1]; float c = (x - p.X) / 2f, sg = p.Y > 0f ? 1f : -1f;   // 每一折從上一折的終點高度接著走，半圓轉彎
				for (int u = 1; u < Turn; u++) { float w = MathF.PI * u / Turn; pts.Add(new Vector2(p.X + c - c * MathF.Cos(w), p.Y + sg * c * MathF.Sin(w))); tag.Add(k); }
			}
			for (int t = 0; t <= Straight; t++) { pts.Add(new Vector2(x, a + (b - a) * t / Straight)); tag.Add(0); }
		}
		fold = tag.ToArray(); return pts;
	}
	private static float[] Arc(IList<Vector2> p) { var a = new float[p.Count]; for (int k = 1; k < p.Count; k++) { a[k] = a[k - 1] + Vector2.Distance(p[k], p[k - 1]); } return a; }

	// 彎道裡把橫向位置 u（-1～1）往外攤：照「每一圈的面積」換算，內側不再擠成一點。離彎道越遠越接近原樣
	private float Fan(float s, float u)
	{
		foreach (var (a, b, side) in bends)
		{
			float d = Math.Max(Math.Max(a - s, s - b), 0f) / (Ease * band); if (d >= 1f) { continue; }
			float w = 1f - d, g = curl == null ? pitch / band : CurlAt(s), rho = g - u * side, lo = g - 1f, hi = g + 1f; w = w * w * (3f - 2f * w) * Spread;
			float even = MathF.Sqrt(lo * lo + MathHelper.Clamp((rho - lo) / (hi - lo), 0f, 1f) * (hi * hi - lo * lo));
			u = (g - (rho + (even - rho) * w)) * side;
		}
		return u;
	}
	private float CurlAt(float s) { int k = Segment(s); return MathHelper.Lerp(curl[k], curl[k + 1], MathHelper.Clamp((s - arc[k]) / Math.Max(arc[k + 1] - arc[k], 1e-9f), 0f, 1f)); }
	private int Segment(float s) { int lo = 0, hi = arc.Length - 2; while (lo < hi) { int m = (lo + hi + 1) >> 1; if (arc[m] <= s) { lo = m; } else { hi = m - 1; } } return lo; }
	private float Unfan(float s, float v)                            // Fan 的反算（單調，對分找）
	{
		bool near = false; foreach (var (a, b, _) in bends) { near |= s > a - Ease * band && s < b + Ease * band; }
		if (!near) { return v; }
		float lo = -1f, hi = 1f; for (int i = 0; i < 14; i++) { float m = (lo + hi) * 0.5f; if (Fan(s, m) < v) { lo = m; } else { hi = m; } }
		return (lo + hi) * 0.5f;
	}
	private Vector2 At(float s, float u)
	{
		int lo = Segment(s);
		float f = MathHelper.Clamp((s - arc[lo]) / Math.Max(arc[lo + 1] - arc[lo], 1e-9f), 0f, 1f);
		Vector2 p = Vector2.Lerp(path[lo], path[lo + 1], f), n = Vector2.Lerp(normal[lo], normal[lo + 1], f); float nl = n.Length(); if (nl > 1e-6f) { n /= nl; }
		return p + n * (Fan(s, u) * band * 0.5f);
	}
	private Vector2 Base(Vector2 v) => At(MathHelper.Clamp((v.X / 60f - x0) / (x1 - x0), 0f, 1f) * arc[^1], (v.Y / 60f - hh) / hh * Edge);

	// 官方地圖座標 → 桌面座標（站點本身請用 Placed，這裡給站點以外的地方用）
	internal Vector2 ToTable(Vector2 v) { Vector2 p = Base(v); return Table(p + Shift(p, first, first, placed)); }

	// ───── 預先算好的場（網格，雙線性取樣）─────
	internal const int Grid = 256;
	internal float[] Progress, Zone; internal Vector2[] Back;     // 戰役進度 0～1（輻射、干擾）、海域編號 0～4（地形配色）、反查官方座標（迷霧、拖曳）

	// 照網頁 PF／PZ：每一點看附近站點（桌面位置 pos、官方 x、海域 zone）
	internal void BuildFields(IList<(Vector2 pos, float x, int zone)> stations)
	{
		int n = Grid; Progress = new float[n * n]; Zone = new float[n * n]; Back = new Vector2[n * n];
		float s2 = 18f * unit * unit, cell = Size / n;
		var bandPts = new Vector2[path.Length]; for (int k = 0; k < path.Length; k++) { bandPts[k] = path[k]; }
		System.Threading.Tasks.Parallel.For(0, n, j =>
		{
			for (int i = 0; i < n; i++)
			{
				var p = new Vector2((i + 0.5f) * cell, (j + 0.5f) * cell);
				float sw = 0f, sv = 0f, d1 = float.MaxValue, d2 = float.MaxValue; int z1 = 0, z2 = 0;
				foreach (var st in stations)
				{
					float dd = Vector2.DistanceSquared(st.pos, p); if (dd < d1) { d1 = dd; z1 = st.zone; }
				}
				foreach (var st in stations) { float w = MathF.Exp((d1 - Vector2.DistanceSquared(st.pos, p)) / s2); sw += w; sv += w * st.x; }   // 以最近的站為準：離站點再遠（環形中間、U 形兩側）也有值
				foreach (var st in stations) { if (st.zone == z1) { continue; } float dd = Vector2.DistanceSquared(st.pos, p); if (dd < d2) { d2 = dd; z2 = st.zone; } }

				float wx = p.X / unit - 1f, wy = p.Y / unit - R - 1f;     // 跟網頁同一個座標、同一組正弦起伏
				float wv = MathF.Sin(wx * 0.37f + wy * 0.21f) * 1.2f + MathF.Sin(wx * 0.13f - wy * 0.41f + 1.7f) * 1.6f + MathF.Sin(wx * 0.71f + wy * 0.53f + 4f) * 0.6f;
				float k = d2 == float.MaxValue ? 0f : 0.5f * (1f - MathHelper.Clamp(((MathF.Sqrt(d2) - MathF.Sqrt(d1)) / unit + wv * 1.6f) / 10f, -1f, 1f));   // 照網頁：交界約 20 單位寬的柔和漸層
				Zone[j * n + i] = z1 + (z2 - z1) * k;
				// 反查：找蛇行帶中線上最近的點，換回官方座標（帶子外的地方算到最近的帶子上）
				Vector2 b0 = p / unit - new Vector2(R + 1f) + middle; b0 += Shift(b0, placed, placed, first);   // 先退回打底的位置
				int bk = 0; float bd = float.MaxValue;
				for (int k2 = 0; k2 < bandPts.Length; k2++) { float dd = Vector2.DistanceSquared(bandPts[k2], b0); if (dd < bd) { bd = dd; bk = k2; } }
				int ka = Math.Max(0, bk - 1), kb = Math.Min(bandPts.Length - 1, bk + 1); Vector2 ab = bandPts[kb] - bandPts[ka]; float ll = ab.LengthSquared();
				float t = ll < 1e-9f ? 0f : MathHelper.Clamp(Vector2.Dot(b0 - bandPts[ka], ab) / ll, 0f, 1f);
				float sa = MathHelper.Lerp(arc[ka], arc[kb], t); Vector2 foot = bandPts[ka] + ab * t, nn = Vector2.Lerp(normal[ka], normal[kb], t); if (nn.LengthSquared() > 1e-9f) { nn.Normalize(); }
				float tv = Vector2.Dot(b0 - foot, nn);
				Progress[j * n + i] = sw > 1e-9f ? MathHelper.Clamp(sv / sw / MapWidth, 0f, 1f) : MathHelper.Clamp(p.X / Size, 0f, 1f);   // 形狀照網頁第一版：附近站點的戰役進度
				Back[j * n + i] = new Vector2((x0 + sa / arc[^1] * (x1 - x0)) * 60f, hh * 60f + Unfan(sa, tv / (band * 0.5f)) / Edge * hh * 60f);
			}
		});
		// 照網頁：換成「桌面面積排名」，輻射 0～100% 線性蓋滿整張桌面（50%＝蓋住一半面積）
		var inDisc = new List<float>(n * n); Vector2 c0 = Center; float rr = R * unit;
		for (int j = 0; j < n; j++) { for (int i = 0; i < n; i++) { if (Vector2.Distance(new Vector2((i + 0.5f) * cell, (j + 0.5f) * cell), c0) <= rr) { inDisc.Add(Progress[j * n + i]); } } }
		inDisc.Sort(); var sorted = inDisc.ToArray();
		if (sorted.Length > 0) { for (int q = 0; q < Progress.Length; q++) { int lo = 0, hi = sorted.Length; float v = Progress[q]; while (lo < hi) { int mid = (lo + hi) >> 1; if (sorted[mid] < v) { lo = mid + 1; } else { hi = mid; } } Progress[q] = (float)lo / sorted.Length; } }
	}
	internal float Units => Size / unit;     // 桌面邊長（排法單位，跟網頁座標同尺度；輻射雜訊用）

	private void Cell(Vector2 p, out int i0, out int j0, out float fx, out float fy)
	{
		float gx = p.X / Size * Grid - 0.5f, gy = p.Y / Size * Grid - 0.5f; gx = MathHelper.Clamp(gx, 0f, Grid - 1.001f); gy = MathHelper.Clamp(gy, 0f, Grid - 1.001f);
		i0 = (int)gx; j0 = (int)gy; fx = gx - i0; fy = gy - j0;
	}
	internal float ProgressAt(Vector2 p) { Cell(p, out int i, out int j, out float fx, out float fy); int n = Grid; return MathHelper.Lerp(MathHelper.Lerp(Progress[j * n + i], Progress[j * n + i + 1], fx), MathHelper.Lerp(Progress[(j + 1) * n + i], Progress[(j + 1) * n + i + 1], fx), fy); }
	internal float ZoneAt(Vector2 p) { Cell(p, out int i, out int j, out float fx, out float fy); int n = Grid; return MathHelper.Lerp(MathHelper.Lerp(Zone[j * n + i], Zone[j * n + i + 1], fx), MathHelper.Lerp(Zone[(j + 1) * n + i], Zone[(j + 1) * n + i + 1], fx), fy); }
	internal Vector2 ToMap(Vector2 p) { Cell(p, out int i, out int j, out float fx, out float fy); int n = Grid; return Vector2.Lerp(Vector2.Lerp(Back[j * n + i], Back[j * n + i + 1], fx), Vector2.Lerp(Back[(j + 1) * n + i], Back[(j + 1) * n + i + 1], fx), fy); }
}
