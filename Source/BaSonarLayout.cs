using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Ba.SonarMap;

// 照網頁的圓桌站點排法（MAPF）：官方細長地圖沿一條在圓桌裡上下來回 3 折的蛇行帶鋪開，航線逐點跟著折，所以不會交叉。
// 只改畫面上的位置；存檔、航程、官方判斷都照原版座標。同一張地圖每次結果一樣（不用亂數）。
// 桌面座標＝網頁座標（官方/60，距離 ×2）×W，再平移到 (0,0)～(Size,Size) 的正方形裡。
internal sealed class SnakeLayout
{
	private const int Folds = 3; private const float LS = 2f;
	private readonly float mw, hh, band, unit, shiftX, shiftY;
	private readonly Vector2[] path; private readonly float[] arc; private readonly Vector2[] normal;
	internal readonly float R, Size, MapWidth;                    // 桌面座標：蛇行帶外圈半徑（網頁單位）、正方形邊長、官方地圖寬
	internal Vector2 Center => new Vector2(R + 1f, R + 1f) * unit;

	internal SnakeLayout(float mapWidth, float mapHeight, float unitSize)
	{
		MapWidth = Math.Max(1f, mapWidth); unit = unitSize;
		mw = MapWidth / 60f; hh = Math.Max(1f, mapHeight) / 2f / 60f; band = mapHeight / 60f * LS; float len = mw * LS;
		List<Vector2> best = null; float r = Math.Max(10f, band * 1.5f);
		for (; r <= 400f; r += 1f) { best = Path(r); if (Arc(best)[^1] >= len * 0.98f) { break; } }   // 網頁從 40 起每次 +1，找到長度夠的半徑
		R = r; path = best.ToArray(); arc = Arc(best);
		normal = new Vector2[path.Length];
		for (int k = 0; k < path.Length; k++)
		{
			Vector2 a = path[Math.Max(0, k - 1)], b = path[Math.Min(path.Length - 1, k + 1)], t = b - a; float l = t.Length(); if (l < 1e-6f) { l = 1f; }
			normal[k] = new Vector2(-t.Y / l, t.X / l);                // 每點的法線（前後平均），中間平滑內插，彎道內側才不會疊
		}
		shiftX = 1f; shiftY = R + 1f; Size = (2f * R + 2f) * unit;
	}

	private List<Vector2> Path(float r)
	{
		var pts = new List<Vector2>();
		for (int k = 0; k < Folds; k++)
		{
			float x = r - Folds * band / 2f + band * (k + 0.5f), h = MathF.Sqrt(Math.Max(0f, r * r - (x - r) * (x - r))) - band * 0.5f, b = k % 2 == 0 ? -h : h, a = k == 0 ? -b : pts[^1].Y;
			if (k > 0)
			{
				Vector2 p = pts[^1]; float rr = (x - p.X) / 2f, sg = p.Y > 0f ? 1f : -1f;   // 每一折從上一折的終點高度接著走，半圓轉彎
				for (int u = 1; u < 23; u++) { float w = MathF.PI * u / 23f; pts.Add(new Vector2(p.X + rr - rr * MathF.Cos(w), p.Y + sg * rr * MathF.Sin(w))); }
			}
			for (int t = 0; t <= 40; t++) { pts.Add(new Vector2(x, a + (b - a) * t / 40f)); }
		}
		return pts;
	}
	private static float[] Arc(List<Vector2> p) { var a = new float[p.Count]; for (int k = 1; k < p.Count; k++) { a[k] = a[k - 1] + Vector2.Distance(p[k], p[k - 1]); } return a; }

	// 官方地圖座標 → 桌面座標
	internal Vector2 ToTable(Vector2 v)
	{
		float sv = MathHelper.Clamp(v.X / 60f / mw, 0f, 1f) * arc[^1], tv = ((v.Y - hh * 60f) / 60f) / hh * (band / 2f) * 0.9f;
		int k = 0; while (k < arc.Length - 2 && arc[k + 1] < sv) { k++; }
		float f = (sv - arc[k]) / Math.Max(arc[k + 1] - arc[k], 1e-9f);
		Vector2 p = Vector2.Lerp(path[k], path[k + 1], f), n = Vector2.Lerp(normal[k], normal[k + 1], f); float nl = n.Length(); if (nl > 1e-6f) { n /= nl; }
		Vector2 w = p + n * tv; return new Vector2(w.X + shiftX, w.Y + shiftY) * unit;
	}

	// ───── 預先算好的場（網格，雙線性取樣）─────
	internal const int Grid = 256;
	internal float[] Progress, Zone; internal Vector2[] Back;     // 戰役進度 0～1（輻射、干擾）、海域編號 0～4（地形配色）、反查官方座標（迷霧、拖曳）

	// 照網頁 PF／PZ：每一點看附近站點（桌面位置 pos、官方 x、海域 zone）
	internal void BuildFields(IList<(Vector2 pos, float x, int zone)> stations)
	{
		int n = Grid; Progress = new float[n * n]; Zone = new float[n * n]; Back = new Vector2[n * n];
		float s2 = 18f * unit * unit, cell = Size / n;
		var bandPts = new Vector2[path.Length]; for (int k = 0; k < path.Length; k++) { bandPts[k] = new Vector2(path[k].X + shiftX, path[k].Y + shiftY) * unit; }
		System.Threading.Tasks.Parallel.For(0, n, j =>
		{
			for (int i = 0; i < n; i++)
			{
				var p = new Vector2((i + 0.5f) * cell, (j + 0.5f) * cell);
				float sw = 0f, sv = 0f, d1 = float.MaxValue, d2 = float.MaxValue; int z1 = 0, z2 = 0;
				foreach (var st in stations)
				{
					float dd = Vector2.DistanceSquared(st.pos, p), w = MathF.Exp(-dd / s2); sw += w; sv += w * st.x;
					if (dd < d1) { d1 = dd; z1 = st.zone; }
				}
				foreach (var st in stations) { if (st.zone == z1) { continue; } float dd = Vector2.DistanceSquared(st.pos, p); if (dd < d2) { d2 = dd; z2 = st.zone; } }

				float wx = p.X / unit - shiftX, wy = p.Y / unit - shiftY;     // 跟網頁同一個座標、同一組正弦起伏
				float wv = MathF.Sin(wx * 0.37f + wy * 0.21f) * 1.2f + MathF.Sin(wx * 0.13f - wy * 0.41f + 1.7f) * 1.6f + MathF.Sin(wx * 0.71f + wy * 0.53f + 4f) * 0.6f;
				float k = d2 == float.MaxValue ? 0f : 0.5f * (1f - MathHelper.Clamp(((MathF.Sqrt(d2) - MathF.Sqrt(d1)) / unit + wv * 1.6f) / 10f, -1f, 1f));   // 照網頁：交界約 20 單位寬的柔和漸層
				Zone[j * n + i] = z1 + (z2 - z1) * k;
				// 反查：找蛇行帶中線上最近的點，換回官方座標（帶子外的地方算到最近的帶子上）
				int bk = 0; float bd = float.MaxValue;
				for (int k2 = 0; k2 < bandPts.Length; k2++) { float dd = Vector2.DistanceSquared(bandPts[k2], p); if (dd < bd) { bd = dd; bk = k2; } }
				int ka = Math.Max(0, bk - 1), kb = Math.Min(bandPts.Length - 1, bk + 1); Vector2 ab = bandPts[kb] - bandPts[ka]; float ll = ab.LengthSquared();
				float t = ll < 1e-9f ? 0f : MathHelper.Clamp(Vector2.Dot(p - bandPts[ka], ab) / ll, 0f, 1f);
				float sa = MathHelper.Lerp(arc[ka], arc[kb], t); Vector2 foot = bandPts[ka] + ab * t, nn = Vector2.Lerp(normal[ka], normal[kb], t); if (nn.LengthSquared() > 1e-9f) { nn.Normalize(); }
				float tv = Vector2.Dot(p - foot, nn) / unit;
				Progress[j * n + i] = sw > 1e-9f ? MathHelper.Clamp(sv / sw / MapWidth, 0f, 1f) : MathHelper.Clamp(p.X / Size, 0f, 1f);   // 形狀照網頁第一版：附近站點的戰役進度
				Back[j * n + i] = new Vector2(sa / arc[^1] * mw * 60f, hh * 60f + tv / ((band / 2f) * 0.9f) * hh * 60f);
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
