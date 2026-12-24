using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 立體聲納台的畫面：只管畫，不碰遊戲資料。座標用官方大地圖的單位，高度也是同一個單位。
internal sealed class SonarView : IDisposable
{
	// 站點：Kind 0 一般（On＝所在或相鄰，比較亮）、2 任務、3 事件、4 遭襲
	internal struct Station { internal Vector2 Pos; internal Color Color; internal int Kind; internal bool On; internal float Dim; internal bool Minimal; internal float Pop, Foot; }   // Dim＝亮度（0＝照 On 的預設）；Minimal＝任務／事件的極簡標記；Foot＝立柱頂端的高度（停在圖示下緣；0＝預設）
	// 航線：Path 至少兩點（地圖座標，由 A 往 B）；On＝跟所在站點相連；Flow 1＝往 B 流、-1＝往 A 流；Length＝官方距離（刻度用）
	internal struct Route { internal Vector2[] Path; internal bool On, Passed; internal int Flow; internal float Length, CutA, CutB; }   // Passed＝走過的航線；CutA、CutB＝兩端被站點圖示蓋住的比例，不畫（航線停在圖示外緣，不伸進圖示裡）
	// 移動中的派系潛艇：Vis＝出現程度（桌緣、啟動波）
	internal struct Traveler { internal Vector2 Pos, Heading; internal Color Color; internal bool Attack, Flash; internal float Vis; }   // Attack＝衝著玩家來的（紅）；Flash＝官方任務圖示設了 pulsate（會閃）
	internal readonly List<Route> Routes2 = new List<Route>();
	// 潛艇路徑線蓋住的航線段（12-21）：這些航線上、靠近這些點的靜態虛線不畫，改由路徑線取代
	internal readonly HashSet<Vector2[]> CoverPaths = new HashSet<Vector2[]>(); internal readonly List<Vector2> CoverPts = new List<Vector2>();
	private bool CoverHit(Vector2 p, float r) { float rr = r * r; for (int i = 0; i < CoverPts.Count; i++) { if (Vector2.DistanceSquared(CoverPts[i], p) < rr) { return true; } } return false; }
	internal readonly List<Traveler> Travelers = new List<Traveler>();
	internal const float W = Top / 2.9f;                         // 網頁 1 單位＝多少地圖單位（網頁立柱高 2.9）
	internal float PinScale => Math.Max(0.5f, Zoom) / Zoom;      // 拉遠時圖示、立柱只縮到一半（網頁 sc2＝max(.5,s)）
	internal float TopH => Top * PinScale;

	internal const float Top = 95f;          // 圖示離檯面的高度
	private const float Distance = 2.55f, Near = 0.3f, Far = 9f;   // 照網頁：鏡頭距離＝桌面半徑 2.55 倍（網頁 25.5／10）
	private const float Cell = 2.5f;                            // 地形格距：網頁比例下起伏比以前密一倍，格子也密一倍
	private const int TileRows = 512;                            // 地形一塊有幾排：左右、上下都切塊，桌面照到哪就鋪到哪，沒有邊界（12-22：上下以前只多鋪一點，拖到邊緣會看到一大片黑）
	private const int ChunkCells = 32;

	private sealed class Chunk { internal VertexBuffer Buffer; internal VertexPositionColor[] Data; internal int Version; internal int Used; }

	// 畫面這一刻的鏡頭；圖示位置跟 3D 畫面用同一份，才會對得準
	internal Vector2 Center, Focus;
	internal float Zoom = 1f, Push = 1f, Yaw, Pitch = 0.86f, Radius = 600f;   // Zoom＝地圖在桌上的比例（≤1 拉遠）、Push＝鏡頭往前推（≥1 拉近）
	internal Vector2 Target;                                                   // 鏡頭看的點（桌面單位，相對桌心）
	private float scale, cy, sy, cp, sp, dist = Distance, pxR = 400f;

	internal Vector2[][] Routes = Array.Empty<Vector2[]>();          // 航線（地圖座標），地形會讓出水道
	internal Func<float, Vector3> BiomeColor = _ => new Vector3(0.24f, 0.55f, 0.66f);   // 底部進度線用
	internal Func<float, float> BiomeIndex = _ => 2f;                // 地形配色：0 寒冷深穴 … 4 熱液廢土（可以是中間值）
	internal float BootAge = 99f;                                   // 打開地圖後的秒數（啟動效果）
	internal float SubHeight = Top;                                 // 潛艇該在的高度：航道上＝航道高度，停靠＝站點圖示下方
	private float subHeight = Top;
	internal Func<Vector2, float> Discovered = _ => 1f;
	internal Func<Vector2, float> ZoneAt;                             // 圓桌排法：每一點的海域（照網頁 PZ，看附近站點）
	internal Texture2D RadField; internal float TableSize = 1f, RadWidth = 8000f, TableUnits = 100f;   // 每一點的戰役進度（輻射沿進度推進）、桌面座標邊長、官方地圖寬
	internal float HudSeeA, HudSeeB, HudFocusX;                      // 進度線上「看得到的範圍」和視角位置（官方座標）
	internal int DiscoveredVersion;
	internal float MapHeight = 800f;
	internal bool Radiation; internal float RadiationX; internal Vector3 RadiationColor;
	internal float PingAge = 99f, PingStrength = 1f; internal Vector2 PingOrigin;
	internal float FogTurned = 9f, FogPing = 99f;      // 戰爭迷霧：到站後掃描線轉了幾圈、聲納波前距離（檯面半徑＝1）；9、99＝全部打開
	internal float SweepAngle => sweep;

	private readonly GraphicsDevice device;
	private readonly Effect effect;
	private readonly Dictionary<(int, int), Chunk> chunks = new Dictionary<(int, int), Chunk>();
	private IndexBuffer indices; private int frame;
	private RenderTarget2D target;
	internal int Width, Height;                                             // 畫面大小；畫布可能比較小（降畫質時）
	internal int Quality;                                                   // 0＝原本、1＝關抗鋸齒＋八成解析度、2＝六成解析度

	// 關掉大地圖就放掉畫布（2K 螢幕約 120 MB、4K 約 270 MB 顯示卡記憶體）；地形和著色器很小，留著下次直接用
	internal void ReleaseTargets() { target?.Dispose(); target = null; hud?.Dispose(); hud = null; ReleaseBloom(); Width = Height = 0; }
	private float time, sweep;
	private VertexPositionColorTexture[] quads = new VertexPositionColorTexture[1024]; private int quadCount;
	private static readonly RasterizerState noCull = new RasterizerState { CullMode = CullMode.None, MultiSampleAntiAlias = true };

	internal static readonly BlendState blend = new BlendState { ColorSourceBlend = Blend.One, AlphaSourceBlend = Blend.One, ColorDestinationBlend = Blend.InverseSourceAlpha, AlphaDestinationBlend = Blend.InverseSourceAlpha };

	internal Texture2D Texture => output ?? target;

	internal SonarView(GraphicsDevice device, byte[] shader) { this.device = device; effect = new Effect(device, shader); }

	// 照網頁：桌面半徑＝網頁 10 單位；拉遠（scale<1）地圖在桌上縮小，拉近（push>1）鏡頭往 target 推進
	internal const float CamIn = 1.15f;   // 12-21 定案（照網頁）：鏡頭固定再推近 15%，桌面畫大一點（工作坊留言：繪圖範圍太小）；看整張戰役時也一樣
	internal void SetView(int width, int height, Vector2 focus, float tableScale, float push, Vector2 target, float yaw, float pitch)
	{
		Focus = focus; Zoom = Math.Min(tableScale, 1f); Push = Math.Max(push, 1f) * CamIn; Target = target; Yaw = yaw; Pitch = pitch;
		(sy, cy) = MathF.SinCos(yaw); (sp, cp) = MathF.SinCos(pitch);
		pxR = height * 0.603f * Math.Min(1f, width / (float)Math.Max(1, height) / 1.42f);   // 照網頁：桌面半徑＝畫面高 0.603 倍，畫面太窄時跟著縮
		Radius = 10f * W / Zoom; scale = pxR * Distance; dist = Distance / Push;
		Center = new Vector2(width * 0.5f, height * 0.5f + TopH * cp * (pxR / Radius) * 0.7f);   // 圖示浮在檯面上方，整體往下挪一點才置中
	}

	// 地圖座標＋高度 → 畫布像素。太遠或在鏡頭後面的，往同方向推到畫面外（官方的畫面外箭頭才會指對邊）
	internal Vector2 Project(Vector2 map, float height)
	{
		Vector2 u = (map - Focus) / Radius, v = u - Target; float h = height / Radius;
		float x = v.X * cy - v.Y * sy, y = v.X * sy + v.Y * cy, z = dist - (y * cp + h * sp);
		if (u.LengthSquared() > 3.4f || z < Near)
		{
			// 官方的畫面外任務箭頭貼在左右兩邊、高度跟著圖示，所以左右推出去、高度留在畫面裡
			float side = x < 0f ? -1f : 1f, slope = MathHelper.Clamp(y / Math.Max(MathF.Abs(x), 0.2f), -1f, 1f);
			return new Vector2(Center.X + side * 6000f, Center.Y + slope * Center.Y * 0.6f);
		}
		return Center + new Vector2(x, y * sp - h * cp) * (scale / z);
	}

	// 這一點在畫面上每個地圖單位約幾像素（圖示大小、線寬用）
	internal float PixelsPerMap(Vector2 map, float height)
	{
		Vector2 v = (map - Focus) / Radius - Target; float h = height / Radius;
		float z = dist - ((v.X * sy + v.Y * cy) * cp + h * sp); return z < Near ? 0f : scale / z / Radius;
	}

	// 畫布像素 → 某高度平面上的地圖座標
	internal Vector2 Unproject(Vector2 pixel, float height = 0f)
	{
		Vector2 q = (pixel - Center) / scale; float h = height / Radius;      // q.X*z = x ; q.Y*z = y*sp - h*cp ; z = dist - y*cp - h*sp
		float y = (q.Y * (dist - h * sp) + h * cp) / Math.Max(sp + q.Y * cp, 0.05f), z = dist - y * cp - h * sp, x = q.X * z;
		return Focus + (new Vector2(x * cy + y * sy, -x * sy + y * cy) + Target) * Radius;
	}

	// 畫面拖曳的像素 → 地圖位移
	internal Vector2 DragToMap(Vector2 pixels)
	{
		float k = Radius / (pxR * Push), a = pixels.X * k, b = pixels.Y * k / Math.Max(sp, 0.35f);
		return new Vector2(a * cy + b * sy, -a * sy + b * cy);
	}

	// 桌面上的點（桌面單位）：鏡頭往滑鼠推進時用
	internal Vector2 TablePoint(Vector2 pixel) => (Unproject(pixel) - Focus) / Radius;
	internal float TablePixels => pxR;                                         // 預設視角下桌面半徑幾像素（字牌固定大小用）

	// ───── 地形 ─────
	private static float Hash(int x, int y)
	{
		unchecked { uint h = (uint)x * 374761393u + (uint)y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u; return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f; }
	}

	private static float Noise(float x, float y)
	{
		int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y); float fx = x - ix, fy = y - iy;
		fx = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f); fy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);
		float a = Hash(ix, iy), b = Hash(ix + 1, iy), c = Hash(ix, iy + 1), d = Hash(ix + 1, iy + 1);
		return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
	}

	internal static float BaseHeight(Vector2 m)
	{
		float x = m.X / W + 40f, y = m.Y / W + 40f;                 // 照網頁：雜訊座標＝網頁單位
		float a = Noise(x * 0.17f, y * 0.17f) * 1.25f + Noise(x * 0.38f + 7f, y * 0.38f + 7f) * 0.62f + Noise(x * 0.85f + 3f, y * 0.85f + 3f) * 0.30f + Noise(x * 1.9f, y * 1.9f) * 0.12f;
		float r = 1f - MathF.Abs(Noise(x * 0.3f + 20f, y * 0.3f + 20f) * 2f - 1f);
		return (a + r * r * 0.60f - 1.24f) * 150f * (W / 66f);
	}

	private float HeightAt(Vector2 m, List<Vector2> segments)
	{
		const float k = W / 66f; float h = BaseHeight(m), best = 90f * 90f * k * k;
		for (int i = 0; i < segments.Count; i += 2)
		{
			Vector2 a = segments[i], ab = segments[i + 1] - a; float l = ab.LengthSquared();
			float t = l < 1e-3f ? 0f : MathHelper.Clamp(Vector2.Dot(m - a, ab) / l, 0f, 1f);
			best = Math.Min(best, Vector2.DistanceSquared(m, a + ab * t));
		}
		float open = MathHelper.Clamp((MathF.Sqrt(best) / k - 12f) / 78f, 0f, 1f); open = open * open * (3f - 2f * open);
		return Math.Max(h * (0.30f + 0.70f * open), -40f * k);
	}

	private List<Vector2> SegmentsNear(float x0, float x1)
	{
		var list = new List<Vector2>();
		foreach (Vector2[] r in Routes)
		{
			if (Math.Max(r[0].X, r[1].X) < x0 - 50f || Math.Min(r[0].X, r[1].X) > x1 + 50f) { continue; }
			list.Add(r[0]); list.Add(r[1]);
		}
		return list;
	}

	// 某點地形表面的高度（跟地形著色器同一套：水道高度×地形倍率×啟動時長出來的比例；太低的地方被裁掉，露出檯面）
	private Vector2 surfaceAt = new Vector2(float.NaN); private float surfaceRaw;
	internal float SurfaceAt(Vector2 m)
	{
		if (Vector2.DistanceSquared(m, surfaceAt) > 0.25f) { surfaceAt = m; surfaceRaw = HeightAt(m, SegmentsNear(m.X, m.X)); }
		if (surfaceRaw < -5f) { return -6f; }
		float since = BootAge - 0.55f - Vector2.Distance(m, Focus) / Radius / 0.95f, g = MathHelper.Clamp((since - 0.15f) / 0.55f, 0f, 1f) * 6f, f = g - MathF.Floor(g), k = MathHelper.Clamp((f - 0.55f) / 0.45f, 0f, 1f);
		return surfaceRaw * TerrainK * (MathF.Floor(g) + k * k * (3f - 2f * k)) / 6f;
	}
	// 地面（照網頁 __GY）：有地形貼地形表面，地形被裁掉的地方是檯面；站點光圈、光點、立柱底端、潛艇光點都用它，跟掃描線同高
	private readonly Dictionary<Vector2, float> rawGround = new Dictionary<Vector2, float>();
	internal const float FloorY = -6f;
	internal float GroundAt(Vector2 m)
	{
		if (!rawGround.TryGetValue(m, out float raw)) { raw = HeightAt(m, SegmentsNear(m.X, m.X)); if (rawGround.Count > 4096) { rawGround.Clear(); } rawGround[m] = raw; }
		if (raw < -5f) { return FloorY; }
		float since = BootAge - 0.55f - Vector2.Distance(m, Focus) / Radius / 0.95f, g = MathHelper.Clamp((since - 0.15f) / 0.55f, 0f, 1f) * 6f, f = g - MathF.Floor(g), k = MathHelper.Clamp((f - 0.55f) / 0.45f, 0f, 1f);
		return raw * TerrainK * (MathF.Floor(g) + k * k * (3f - 2f * k)) / 6f;
	}
	internal float TerrainK => MathHelper.Lerp(0.45f, 1f, Zoom) / Zoom;   // 地形高度倍率：拉遠時照網頁 mix(.45,1,s)
	internal float Ground(Vector2 m) { return Math.Max(BaseHeight(m) * 0.30f, 0f) * TerrainK; }   // 站點都在航線上，水道裡的高度

	private Chunk GetChunk(int index, int tier, ref int budget)
	{
		const int rows = TileRows + 1;
		if (indices == null)
		{
			var idx = new ushort[ChunkCells * (rows - 1) * 6]; int n = 0, w = ChunkCells + 1;
			for (int y = 0; y < rows - 1; y++) for (int x = 0; x < ChunkCells; x++)
			{
				ushort a = (ushort)(y * w + x), b = (ushort)(a + 1), c = (ushort)(a + w), d = (ushort)(c + 1);
				idx[n++] = a; idx[n++] = b; idx[n++] = c; idx[n++] = b; idx[n++] = d; idx[n++] = c;
			}
			indices = new IndexBuffer(device, IndexElementSize.SixteenBits, idx.Length, BufferUsage.WriteOnly); indices.SetData(idx);
		}
		if (!chunks.TryGetValue((index, tier), out Chunk chunk))
		{
			if (budget-- <= 0) { return null; }
			float x0 = index * ChunkCells * Cell, top = tier * TileRows * Cell; int w = ChunkCells + 1;
			var data = new VertexPositionColor[w * rows]; List<Vector2> segs = SegmentsNear(x0, x0 + ChunkCells * Cell);
			// 離所有航線都很遠的那幾排（多做出來的邊界大多是這種）：航線壓不到它，高度就是底圖的起伏，不必逐段量距離（結果跟 HeightAt 一樣）
			const float hk = W / 66f; float segY0 = float.MaxValue, segY1 = float.MinValue, reach = 90f * hk + 1f;
			for (int i = segs.Count - 2; i >= 0; i -= 2) { if (Math.Max(segs[i].Y, segs[i + 1].Y) < top - reach || Math.Min(segs[i].Y, segs[i + 1].Y) > top + TileRows * Cell + reach) { segs.RemoveRange(i, 2); } }   // 壓不到這一塊的航線不用量
			for (int i = 0; i < segs.Count; i++) { segY0 = Math.Min(segY0, segs[i].Y); segY1 = Math.Max(segY1, segs[i].Y); }
			System.Threading.Tasks.Parallel.For(0, rows, y =>
			{
				for (int x = 0; x < w; x++)
				{
					var m = new Vector2(x0 + x * Cell, top + y * Cell);
					data[y * w + x].Position = new Vector3(m, m.Y < segY0 - reach || m.Y > segY1 + reach ? Math.Max(BaseHeight(m), -40f * hk) : HeightAt(m, segs));
				}
			});
			chunk = new Chunk { Data = data, Version = -1, Buffer = new VertexBuffer(device, typeof(VertexPositionColor), data.Length, BufferUsage.WriteOnly) };
			chunks[(index, tier)] = chunk;
		}
		if (chunk.Version != DiscoveredVersion)
		{
			int w = ChunkCells + 1; VertexPositionColor[] cd = chunk.Data;
			System.Threading.Tasks.Parallel.For(0, rows, y =>
			{
				for (int x = 0; x < w; x++)
				{
					ref VertexPositionColor v = ref cd[y * w + x]; var m = new Vector2(v.Position.X, v.Position.Y);
					float b = MathHelper.Clamp((ZoneAt != null ? ZoneAt(m) : BiomeIndex(m.X)) / 4f, 0f, 1f);     // 紅色欄放海域編號，著色器照網頁的三段配色上色
					v.Color = new Color(b, 0f, 0f) { A = (byte)(MathHelper.Clamp(Discovered(m), 0f, 1f) * 255f) };
				}
			});
			chunk.Buffer.SetData(chunk.Data); chunk.Version = DiscoveredVersion;
		}
		chunk.Used = frame;
		return chunk;
	}

	internal void ClearTerrain()
	{
		foreach (Chunk c in chunks.Values) { c.Buffer.Dispose(); }
		chunks.Clear(); indices?.Dispose(); indices = null; rawGround.Clear();
	}

	// ───── 站點圈與細線 ─────
	private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color color, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud)
	{
		if (quadCount + 6 > quads.Length) { Array.Resize(ref quads, quads.Length * 2); }
		quads[quadCount++] = new VertexPositionColorTexture(a, color, ua); quads[quadCount++] = new VertexPositionColorTexture(b, color, ub); quads[quadCount++] = new VertexPositionColorTexture(c, color, uc);
		quads[quadCount++] = new VertexPositionColorTexture(b, color, ub); quads[quadCount++] = new VertexPositionColorTexture(d, color, ud); quads[quadCount++] = new VertexPositionColorTexture(c, color, uc);
	}

	// 桌面的 16 邊形（檯面、掃描殘光用）。頂點角度含 45 度，外圍那一圈才能剛好接到方形的四個角；頭尾同一點，不留縫
	private const float FloorIn = 1.224f, SweepIn = 1.02f;                // 外接圓半徑：邊的中點分別離桌心 1.2、1.0（一點不少）
	private static readonly Vector2[] gon = MakeGon();
	private static Vector2[] MakeGon() { var g = new Vector2[17]; for (int i = 0; i < 16; i++) { float a = i * MathHelper.TwoPi / 16f; g[i] = new Vector2(MathF.Cos(a), MathF.Sin(a)); } g[16] = g[0]; return g; }
	private void Disc(float rc, float y)
	{
		var c = new Vector3(0f, y, 0f);
		for (int i = 0; i < 16; i++) { Vector2 a = gon[i] * rc, b = gon[i + 1] * rc; var pb = new Vector3(b.X, y, b.Y); Quad(c, new Vector3(a.X, y, a.Y), pb, pb, Color.White, Vector2.Zero, a, b, b); }
	}
	// 16 邊形以外、到邊長 2e 的方形為止的那一圈
	private void Around(float rc, float e, float y)
	{
		for (int i = 0; i < 16; i++)
		{
			Vector2 a = gon[i] * rc, b = gon[i + 1] * rc, qa = gon[i] * (e / Math.Max(Math.Abs(gon[i].X), Math.Abs(gon[i].Y))), qb = gon[i + 1] * (e / Math.Max(Math.Abs(gon[i + 1].X), Math.Abs(gon[i + 1].Y)));
			Quad(new Vector3(a.X, y, a.Y), new Vector3(b.X, y, b.Y), new Vector3(qa.X, y, qa.Y), new Vector3(qb.X, y, qb.Y), Color.White, a, b, qa, qb);
		}
	}

	// 地面上的圈（種類見 sonar.hlsl RingPS）：UV.x 每 4 一格記種類，顏色透明度由呼叫的地方給
	private void Ring(Vector2 map, float height, float size, Color color, int kind)
	{
		Vector2 u = (map - Focus) / Radius; float s = size / Radius, h = height / Radius, o = kind * 4f;
		Quad(new Vector3(u.X - s, h, u.Y - s), new Vector3(u.X + s, h, u.Y - s), new Vector3(u.X - s, h, u.Y + s), new Vector3(u.X + s, h, u.Y + s), color,
			new Vector2(o - 1f, -1f), new Vector2(o + 1f, -1f), new Vector2(o - 1f, 1f), new Vector2(o + 1f, 1f));
	}

	// 面向鏡頭的柔光點（網頁的 sprite 光點）：radius＝地圖單位，或 world＝true 時直接是桌面單位
	private void Glow(Vector3 table, float r, Color color)
	{
		var R = new Vector3(cy, 0f, -sy) * r; var U = new Vector3(-sp * sy, cp, -sp * cy) * r;
		Quad(table - R + U, table + R + U, table - R - U, table + R - U, color, new Vector2(23f, -1f), new Vector2(25f, -1f), new Vector2(23f, 1f), new Vector2(25f, 1f));
	}
	private void Glow(Vector2 map, float height, float radius, Color color) { Vector2 u = (map - Focus) / Radius; Glow(new Vector3(u.X, height / Radius, u.Y), radius / Radius, color); }

	private void Line(Vector2 a, Vector2 b, float width, Color color, float fadeA = 1f, float fadeB = 1f)
	{
		Vector2 d = b - a; float l = d.Length(); if (l < 0.5f || l > 8000f) { return; }
		d /= l; Vector2 n = new Vector2(-d.Y, d.X) * width;
		Quad(new Vector3(a + n, 0f), new Vector3(a - n, 0f), new Vector3(b + n, 0f), new Vector3(b - n, 0f), color,
			new Vector2(1f, fadeA), new Vector2(-1f, fadeA), new Vector2(1f, fadeB), new Vector2(-1f, fadeB));
	}

	private void Flush(string technique)
	{
		if (quadCount == 0) { return; }
		effect.CurrentTechnique = effect.Techniques[technique]; effect.CurrentTechnique.Passes[0].Apply();
		device.DrawUserPrimitives(PrimitiveType.TriangleList, quads, 0, quadCount / 3); quadCount = 0;
	}

	// ───── 全息潛艇（照網頁）：深色實體＋邊緣光，邊線只畫朝向鏡頭的；前方一道菲涅耳光束 ─────
	// 艇身座標用網頁的單位：前後 f、左右 s、上下 y；乘上 size 變地圖單位
	private VertexPositionColorTexture[] tris = new VertexPositionColorTexture[4096]; private int triCount;
	private readonly List<(Vector3, Vector3, Vector3, Vector3)> edges = new List<(Vector3, Vector3, Vector3, Vector3)>();   // 兩端（艇身座標）、兩邊面的法線
	private Vector2 subMap, subHead, subSide; private float subH, subSize;

	private Vector3 Table(Vector3 l) { Vector2 m = subMap + (subHead * l.X + subSide * l.Z) * subSize; Vector2 u = (m - Focus) / Radius; return new Vector3(u.X, (subH + l.Y * subSize) / Radius, u.Y); }
	private Vector3 TableDir(Vector3 n) { Vector2 m = subHead * n.X + subSide * n.Z; var v = new Vector3(m.X, n.Y, m.Y); return v.LengthSquared() < 1e-12f ? Vector3.Up : Vector3.Normalize(v); }
	private Vector2 Screen(Vector3 l) { Vector2 m = subMap + (subHead * l.X + subSide * l.Z) * subSize; return Project(m, subH + l.Y * subSize); }

	private void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 na, Vector3 nb, Vector3 nc, Vector2 ua, Vector2 ub, Vector2 uc, float alpha)
	{
		if (triCount + 3 > tris.Length) { Array.Resize(ref tris, tris.Length * 2); }
		Color N(Vector3 n) { n = TableDir(n); return new Color(n.X * 0.5f + 0.5f, n.Y * 0.5f + 0.5f, n.Z * 0.5f + 0.5f, alpha); }
		tris[triCount++] = new VertexPositionColorTexture(Table(a), N(na), ua); tris[triCount++] = new VertexPositionColorTexture(Table(b), N(nb), ub); tris[triCount++] = new VertexPositionColorTexture(Table(c), N(nc), uc);
	}
	private void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)    // 平面四邊形（a b c d 依序繞一圈）
	{
		Vector2 U(Vector3 p) => new Vector2(p.X, p.Y);
		Tri(a, b, c, n, n, n, U(a), U(b), U(c), 1f); Tri(a, c, d, n, n, n, U(a), U(c), U(d), 1f);
	}
	// 旋轉體：沿 f 軸，從 f0（半徑 r0）到 f1（半徑 r1），seg 等分；caps＝兩端也算邊（有蓋子）
	private void Lathe(float fc, Func<float, (float f, float r)> at, int rings, int seg, bool capEdges)
	{
		Vector3 P(float f, float r, float a) => new Vector3(fc + f, MathF.Sin(a) * r, MathF.Cos(a) * r);
		for (int j = 0; j < rings; j++)
		{
			var (f0, r0) = at(j / (float)rings); var (f1, r1) = at((j + 1) / (float)rings);
			float df = f1 - f0, dr = r1 - r0, len = MathF.Max(MathF.Sqrt(df * df + dr * dr), 1e-5f); float nf = -dr / len, nr = df / len;
			for (int k = 0; k < seg; k++)
			{
				float a = k * MathHelper.TwoPi / seg, b = (k + 1) * MathHelper.TwoPi / seg, m = (a + b) * 0.5f;
				Vector3 A = P(f0, r0, a), B = P(f0, r0, b), C = P(f1, r1, b), D = P(f1, r1, a);
				Vector3 n = new Vector3(nf, MathF.Sin(m) * nr, MathF.Cos(m) * nr), nPrev = new Vector3(nf, MathF.Sin(m - MathHelper.TwoPi / seg) * nr, MathF.Cos(m - MathHelper.TwoPi / seg) * nr);
				Face(A, B, C, D, n);
				if (r0 > 1e-4f || r1 > 1e-4f) { edges.Add((A, D, n, nPrev)); }                                  // 沿艇身的線
				if (j > 0) { var (fp, rp) = at((j - 1) / (float)rings); float dfp = f0 - fp, drp = r0 - rp, lp = MathF.Max(MathF.Sqrt(dfp * dfp + drp * drp), 1e-5f); edges.Add((A, B, n, new Vector3(-drp / lp, MathF.Sin(m) * dfp / lp, MathF.Cos(m) * dfp / lp))); }
				else if (capEdges && r0 > 1e-4f) { edges.Add((A, B, n, new Vector3(-1f, 0f, 0f))); }
				if (j == rings - 1 && capEdges && r1 > 1e-4f) { edges.Add((D, C, n, new Vector3(1f, 0f, 0f))); }
			}
		}
	}
	private void Box(Vector3 c, Vector3 size)
	{
		Vector3 h = size * 0.5f; Vector3 V(float x, float y, float z) => c + new Vector3(x * h.X, y * h.Y, z * h.Z);
		Vector3 X = Vector3.UnitX, Y = Vector3.UnitY, Z = Vector3.UnitZ;
		Face(V(1, -1, -1), V(1, 1, -1), V(1, 1, 1), V(1, -1, 1), X); Face(V(-1, -1, 1), V(-1, 1, 1), V(-1, 1, -1), V(-1, -1, -1), -X);
		Face(V(-1, 1, -1), V(-1, 1, 1), V(1, 1, 1), V(1, 1, -1), Y); Face(V(-1, -1, 1), V(-1, -1, -1), V(1, -1, -1), V(1, -1, 1), -Y);
		Face(V(-1, -1, 1), V(1, -1, 1), V(1, 1, 1), V(-1, 1, 1), Z); Face(V(1, -1, -1), V(-1, -1, -1), V(-1, 1, -1), V(1, 1, -1), -Z);
		float[] s = { -1f, 1f };
		foreach (float a in s) foreach (float b in s)
		{
			edges.Add((V(-1, a, b), V(1, a, b), Y * a, Z * b)); edges.Add((V(a, -1, b), V(a, 1, b), X * a, Z * b)); edges.Add((V(a, b, -1), V(a, b, 1), X * a, Y * b));
		}
	}

	private float hullAlpha = 1f;
	private void Hull(Vector2 map, float height, Vector2 heading, float size, int seg, float head)
	{
		subMap = map; subH = height; subSize = size;
		subHead = heading.LengthSquared() < 1e-6f ? Vector2.UnitX : Vector2.Normalize(heading); subSide = new Vector2(-subHead.Y, subHead.X);
		triCount = 0; edges.Clear();
		Lathe(0f, t => (-0.55f + 1.1f * t, 0.3f), 1, seg, true);                                                                    // 艇身（不封口）
		Lathe(0.55f, t => { float a = t * MathHelper.PiOver2; return (MathF.Sin(a) * 0.3f * head, MathF.Cos(a) * 0.3f); }, 3, seg, false);   // 艇首半球
		Lathe(-0.55f, t => (-0.5f * t, 0.3f * (1f - t)), 1, seg, false);                                                           // 艇尾錐（不封口）
		Box(new Vector3(0.05f, 0.4f, 0f), new Vector3(0.4f, 0.26f, 0.2f));                                                       // 指揮塔
		Box(new Vector3(-0.85f, 0f, 0f), new Vector3(0.2f, 0.04f, 0.8f));                                                        // 尾舵
	}

	// flat＝派系潛艇（平面深色實體、邊線和光束用派系色）；否則是自己的全息潛艇
	private void DrawHull(bool flat, float fillAlpha, Color edge, Vector3 beam, float ui)
	{
		Set("Px", 0f, 0f, 0f, flat ? 1f : 0f);
		int n = triCount; if (flat) { for (int i = 0; i < n; i++) { tris[i].Color.A = (byte)(MathHelper.Clamp(fillAlpha, 0f, 1f) * 255f); } }
		effect.CurrentTechnique = effect.Techniques["Holo"]; effect.CurrentTechnique.Passes[0].Apply();
		device.DepthStencilState = DepthStencilState.Default; device.BlendState = flat ? blend : BlendState.Opaque;
		if (n > 0) { device.DrawUserPrimitives(PrimitiveType.TriangleList, tris, 0, n / 3); }
		// 前燈：錐形光束，尖端在艇首前，往前張開
		triCount = 0; const int seg = 24, rings = 8;
		for (int j = 0; j < rings; j++) for (int k = 0; k < seg; k++)
		{
			float t0 = j / (float)rings, t1 = (j + 1) / (float)rings, a = k * MathHelper.TwoPi / seg, b = (k + 1) * MathHelper.TwoPi / seg;
			Vector3 P(float t, float an) => new Vector3(0.7f + 3f * t, MathF.Sin(an) * 0.8f * t, MathF.Cos(an) * 0.8f * t);
			Vector3 N(float an) => new Vector3(-0.8f, MathF.Sin(an) * 3f, MathF.Cos(an) * 3f);
			Vector2 U(float t, float an) => new Vector2(t, an);
			Tri(P(t0, a), P(t0, b), P(t1, b), N(a), N(b), N(b), U(t0, a), U(t0, b), U(t1, b), 1f);
			Tri(P(t0, a), P(t1, b), P(t1, a), N(a), N(b), N(a), U(t0, a), U(t1, b), U(t1, a), 1f);
		}
		Set("Px", beam.X, beam.Y, beam.Z, flat ? 1f : 0f);
		effect.CurrentTechnique = effect.Techniques["Beam"]; effect.CurrentTechnique.Passes[0].Apply();
		device.DepthStencilState = DepthStencilState.DepthRead; device.BlendState = blend;   // 光束輸出的透明度是 0：要用預乘混色才是純疊加（內建的 Additive 會乘上透明度，整個光束就不見了）
		device.DrawUserPrimitives(PrimitiveType.TriangleList, tris, 0, triCount / 3);
		triCount = 0; Set("Px", 0f, 0f, 0f, 0f);
		// 邊線：兩邊的面有一面朝鏡頭才畫（背面的線被艇身擋住）
		var cam = new Vector3(Target.X + dist * cp * sy, dist * sp, Target.Y + dist * cp * cy);
		foreach (var (a, b, n0, n1) in edges)
		{
			Vector3 mid = (Table(a) + Table(b)) * 0.5f, toCam = cam - mid;
			if (Vector3.Dot(TableDir(n0), toCam) <= 0f && Vector3.Dot(TableDir(n1), toCam) <= 0f) { continue; }
			Line(Screen(a), Screen(b), 1.5f * ui, edge);
		}
	}

	private void Set(string name, float x, float y, float z, float w) { effect.Parameters[name].SetValue(new Vector4(x, y, z, w)); }

	// ───── 泛光（照網頁）：取出亮處 → 五層逐漸縮小的模糊 → 加權疊成一張 → 跟原畫面合成（太亮的地方壓回原色相，不變白） ─────
	private const int Levels = 5;
	private RenderTarget2D output, sum; private readonly RenderTarget2D[] bloomA = new RenderTarget2D[Levels], bloomB = new RenderTarget2D[Levels];
	private static readonly float[] weights = { 0.14f, 0.18f, 0.22f, 0.23f, 0.23f }, wobble = { 0f, 0.6f, 1f, 1.4f, 1.8f };
	private readonly VertexPositionColorTexture[] screenQuad = new VertexPositionColorTexture[6];

	private void ReleaseBloom()
	{
		output?.Dispose(); output = null; sum?.Dispose(); sum = null;
		for (int i = 0; i < Levels; i++) { bloomA[i]?.Dispose(); bloomA[i] = null; bloomB[i]?.Dispose(); bloomB[i] = null; }
	}

	private void Pass(string technique, RenderTarget2D dst, Texture2D a, Texture2D b, float px, float py, float weight, float threshold, BlendState state)
	{
		device.SetRenderTarget(dst); device.BlendState = state;
		effect.Parameters["Tex"].SetValue(a); effect.Parameters["Tex2"].SetValue(b);
		Set("Px", px, py, weight, threshold);
		effect.CurrentTechnique = effect.Techniques[technique]; effect.CurrentTechnique.Passes[0].Apply();
		device.DrawUserPrimitives(PrimitiveType.TriangleList, screenQuad, 0, 2);
		device.SetRenderTarget(null); device.Textures[0] = null; device.Textures[1] = null;
	}

	private void Bloom(int w, int h)
	{
		if (output == null || output.IsDisposed || output.Width != w || output.Height != h)
		{
			ReleaseBloom();
			output = new RenderTarget2D(device, w, h, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
			int x = w, y = h;
			for (int i = 0; i < Levels; i++)
			{
				x = Math.Max(1, x >> 1); y = Math.Max(1, y >> 1);
				bloomA[i] = new RenderTarget2D(device, x, y, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
				bloomB[i] = new RenderTarget2D(device, x, y, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
			}
			sum = new RenderTarget2D(device, bloomA[0].Width, bloomA[0].Height, false, SurfaceFormat.HalfVector4, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
			Vector3 P(float px, float py) => new Vector3(px, py, 0f);
			screenQuad[0] = new VertexPositionColorTexture(P(-1f, 1f), Color.White, new Vector2(0f, 0f)); screenQuad[1] = new VertexPositionColorTexture(P(1f, 1f), Color.White, new Vector2(1f, 0f));
			screenQuad[2] = new VertexPositionColorTexture(P(-1f, -1f), Color.White, new Vector2(0f, 1f)); screenQuad[3] = screenQuad[1];
			screenQuad[4] = new VertexPositionColorTexture(P(1f, -1f), Color.White, new Vector2(1f, 1f)); screenQuad[5] = screenQuad[2];
		}
		device.DepthStencilState = DepthStencilState.None; device.RasterizerState = noCull;
		Pass("Bright", bloomA[0], target, null, 0f, 0f, 0f, 0.24f, BlendState.Opaque);
		for (int i = 0; i < Levels; i++)
		{
			RenderTarget2D a = bloomA[i];
			Pass("Blur", bloomB[i], i == 0 ? bloomA[0] : bloomA[i - 1], null, 1f / a.Width, 0f, 0f, 0f, BlendState.Opaque);
			Pass("Blur", a, bloomB[i], null, 0f, 1f / a.Height, 0f, 0f, BlendState.Opaque);
		}
		device.SetRenderTarget(sum); device.Clear(Color.Black); device.SetRenderTarget(null);
		for (int i = 0; i < Levels; i++) { Pass("Add", sum, bloomA[i], null, wobble[i], 0f, weights[i], 0f, BlendState.Additive); }   // 各層水波晃動倍率（照網頁 du×0／.6／1／1.4／1.8）
		Pass("Combine", output, target, sum, 0f, 0f, 0f, 0f, BlendState.Opaque);
	}

	// 啟動波（從桌面中心往外）到了才出現；桌緣淡出（網頁 (9.7-r)/.8）；航線、刻度用的「到了沒」
	// 比一個像素還細的線：著色器最少畫兩像素左右，所以改用變淡來表示細（跟網頁的反鋸齒一樣），拉遠時一整片站點才不會變成一堆粗圈
	private float Fine(Vector2 p, float height, float wide) { float x = wide * PixelsPerMap(p, height); return x / (x + 1.8f); }
	internal float BornAt(Vector2 p) => MathHelper.Clamp((BootAge - 0.55f - Vector2.Distance(p, Focus) / Radius / 0.95f - 0.1f) / 0.35f, 0f, 1f);
	internal float EdgeAt(Vector2 p) => MathHelper.Clamp((0.97f - Vector2.Distance(p, Focus) / Radius) / 0.08f, 0f, 1f);
	private bool Shown(Vector2 p) { float r = Vector2.Distance(p, Focus) / Radius; return r < 0.96f && BootAge - 0.55f - r / 0.95f > 0f; }
	internal static Vector2 PathAt(Vector2[] p, float t)
	{
		if (p == null || p.Length == 0) { return Vector2.Zero; }
		if (p.Length == 1 || float.IsNaN(t)) { return p[0]; }   // 防呆：航線點數不足或比例無效時不會越界（fastforwardmap 後曾當機）
		float u = MathHelper.Clamp(t, 0f, 1f) * (p.Length - 1); int i = Math.Clamp((int)u, 0, p.Length - 2); return Vector2.Lerp(p[i], p[i + 1], u - i);
	}
	// 塵點與開機光點的位置（照網頁的亂數公式，每次一樣）
	private static Color Al(Color c, float a) { c.A = (byte)(MathHelper.Clamp(a, 0f, 1f) * 255f); return c; }   // 換透明度、顏色不變（著色器會再乘透明度）
	private static float R1(float v) { float q = MathF.Sin(v * 91.7f) * 4375.5f; return q - MathF.Floor(q); }
	private static readonly Vector3[] Dust = MakeDust();
	private static Vector3[] MakeDust() { var d = new Vector3[260]; for (int i = 0; i < d.Length; i++) { float a = R1(i) * 6.28f, r = MathF.Sqrt(R1(i + 400)) * 1.2f; d[i] = new Vector3(MathF.Cos(a) * r, R1(i + 800) * 6f, MathF.Sin(a) * r); } return d; }
	private static readonly Vector4[] Rise = MakeRise();
	private static Vector4[] MakeRise() { var d = new Vector4[140]; for (int i = 0; i < d.Length; i++) { float Q(float v) { float z = MathF.Sin(v * 91.7f + i * 13.3f) * 4375.5f; return z - MathF.Floor(z); } d[i] = new Vector4(Q(1) * 6.283f, MathF.Sqrt(Q(2)), 0.4f + Q(3), Q(4)); } return d; }

	internal void Render(int width, int height, float delta, List<Station> stations, Vector2 sub, Vector2 heading, float ui)
	{
		frame++; time = (time + delta) % 3600f; sweep = (float)(Barotrauma.Timing.TotalTime * MathHelper.TwoPi / 11.4 % MathHelper.TwoPi);   /* 跟離開按鈕的迷你聲納同一條公式，兩邊轉到同一個角度 */ PingAge += delta; BootAge = Math.Min(BootAge + delta, 99f);
		subHeight += (SubHeight - subHeight) * (1f - MathF.Exp(-delta * 2.6f));
		float size = Quality == 0 ? 1f : Quality == 1 ? 0.8f : 0.6f; int tw = Math.Max(1, (int)(width * size)), th = Math.Max(1, (int)(height * size)), samples = Quality == 0 ? 4 : 0;
		if (target == null || target.IsDisposed || target.Width != tw || target.Height != th)
		{
			target?.Dispose(); target = new RenderTarget2D(device, tw, th, false, SurfaceFormat.Color, DepthFormat.Depth24, samples, RenderTargetUsage.DiscardContents);
		}
		Width = width; Height = height;
		// 世界（x 右、y 上、z 地圖的下方）→ 畫面
		float fx = scale / (width * 0.5f), fy = scale / (height * 0.5f), q = Far / (Far - Near);
		float shift = (Center.Y - height * 0.5f) / (height * 0.5f), tx = Target.X, tz = Target.Y;   // 整體往下挪的量，3D 和圖示要一致；鏡頭看的點 Target
		void Row(string n, float a, float b, float c, float d) => Set(n, a, b, c, d - a * tx - c * tz);
		Row("VP0", fx * cy, 0f, -fx * sy, 0f);
		Row("VP1", -fy * sp * sy + shift * cp * sy, fy * cp + shift * sp, -fy * sp * cy + shift * cp * cy, -shift * dist);
		Row("VP2", -q * cp * sy, -q * sp, -q * cp * cy, q * (dist - Near));
		Row("VP3", -cp * sy, -sp, -cp * cy, dist);
		Set("View", Focus.X, Focus.Y, Radius, time);
		Vector2 ping = (PingOrigin - Focus) / Radius;
		Set("Sweep", sweep, PingAge, ping.X, ping.Y);
		Set("Ping", 0.42f, PingStrength, width, height);
		Vector2 origin = (sub - Focus) / Radius;
		Set("Rad", RadiationX, Radiation ? 1f : 0f, origin.X, origin.Y);
		Set("RadColor", RadiationColor.X, RadiationColor.Y, RadiationColor.Z, RadWidth);
		Set("Boot", BootAge, TerrainK, 1f / Math.Max(1f, TableSize), TableUnits);
		if (RadField != null && !RadField.IsDisposed) { effect.Parameters["Tex"].SetValue(RadField); }
		Set("Cam", tx + dist * cp * sy, dist * sp, tz + dist * cp * cy, 1.0f * Zoom);   // w＝聲納範圍＝偵測範圍（照網頁 10 單位，之後到 15 淡完；12-21 改成原本的兩倍；跟著地圖縮放）
		Set("Fog", FogTurned, FogPing, 0f, 0f);
		Set("Px", 0f, 0f, 0f, 0f);

		RenderTargetBinding[] oldTargets = device.GetRenderTargets(); Rectangle oldScissor = device.ScissorRectangle; SamplerState oldS0 = device.SamplerStates[0], oldS1 = device.SamplerStates[1];   // 取樣器也要還原：我們的著色器會把 0、1 號設成夾邊，官方的水面著色器靠 1 號維持「重複」，而且只在視線效果開著時才自己設回去
		BlendState oldBlend = device.BlendState; DepthStencilState oldDepth = device.DepthStencilState; RasterizerState oldRaster = device.RasterizerState;
		try
		{
			device.SetRenderTarget(target);
			device.Clear(ClearOptions.Target | ClearOptions.DepthBuffer, new Color(1, 4, 7), 1f, 0);
			device.RasterizerState = noCull; device.BlendState = BlendState.Opaque; device.DepthStencilState = DepthStencilState.None;
			const float e = 2.7f; float low = -6f / Radius;
			// 檯面分兩塊畫（12-21 省工，外觀不變）：桌心 1.2 個半徑以內跑完整的檯面著色；外圍只有底色和點陣，用簡單的那一支。兩塊剛好拼成原本那一大片，不重疊
			Disc(FloorIn, low); Flush("Floor");
			Around(FloorIn, e, low); Flush("FloorFar");

			device.BlendState = blend; device.DepthStencilState = DepthStencilState.Default;
			effect.CurrentTechnique = effect.Techniques["Terrain"]; effect.CurrentTechnique.Passes[0].Apply();
			float span = ChunkCells * Cell, wide = Radius * 1.12f; int first = (int)MathF.Floor((Focus.X - wide) / span), last = (int)MathF.Floor((Focus.X + wide) / span),   /* 桌面外一圈的地形先算好、不畫（著色器在桌緣就裁掉）：拖得快時不會晚一步才冒出來 */ budget = frame == 1 ? 512 : 8;
			float tall = TileRows * Cell, y0 = Focus.Y - wide, y1 = Focus.Y + wide; int lo = (int)MathF.Floor(y0 / tall), hi = (int)MathF.Floor(y1 / tall);
			for (int i = first; i <= last; i++)
			{
				float gx = Math.Max(0f, Math.Max(i * span - Focus.X, Focus.X - (i + 1) * span));
				for (int j = lo; j <= hi; j++)
				{
					float gy = Math.Max(0f, Math.Max(j * tall - Focus.Y, Focus.Y - (j + 1) * tall)); if (gx * gx + gy * gy > wide * wide) { continue; }   // 整塊都在圓桌外
					int r0 = Math.Clamp((int)((y0 - j * tall) / Cell) - 1, 0, TileRows), r1 = Math.Clamp((int)((y1 - j * tall) / Cell) + 2, 0, TileRows); if (r1 <= r0) { continue; }
					Chunk c = GetChunk(i, j, ref budget); if (c == null || gx * gx + gy * gy > Radius * Radius) { continue; }
					device.SetVertexBuffer(c.Buffer); device.Indices = indices;
					device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, r0 * ChunkCells * 6, (r1 - r0) * ChunkCells * 2);
				}
			}
			device.SetVertexBuffer(null); device.Indices = null;

			// 掃描線在檯面上的殘光：只在沒有地形的空處（地形寫了深度，擋掉）
			device.DepthStencilState = DepthStencilState.DepthRead; device.BlendState = blend;
			Disc(SweepIn, low);                                               // 殘光只存在桌面內（著色器裡桌面外是 0）：只畫桌面那一塊，不再鋪滿整個畫面
			Flush("FloorSweep");

			float K = PinScale, w = W * K, t = time, top = TopH;
			// 自己的全息潛艇（照網頁：跟著桌上比例縮放，偶爾閃一下）
			float bob = MathF.Sin(t * 1.6f) * 0.05f * w, sh = subHeight * K + bob;
			bool subOn = BootAge > 0.05f;
			if (subOn && EdgeAt(sub) > 0.01f) { Hull(sub, sh, heading, w, 10, 1.1f); DrawHull(false, 1f, new Color(63, 210, 188, 191), Vector3.Zero, ui); }   // 潛艇離桌面太遠（貼近鏡頭）時不畫全息模型，避免被拉成長條
			// 移動中的派系潛艇：平面深色實體＋派系色邊線與光束；攻擊的會閃
			foreach (Traveler v in Travelers)
			{
				if (v.Vis <= 0.01f) { continue; }
				float pulse = v.Flash ? 0.55f + 0.45f * MathF.Sin(t * 6f) : v.Attack ? 0.95f : 0.8f, beam = 0.75f * v.Vis * (v.Flash ? 0.6f + 0.4f * MathF.Sin(t * 6f) : 1f);
				Color ec = v.Color; ec.A = (byte)(MathHelper.Clamp(v.Vis * pulse, 0f, 1f) * 255f);
				if (EdgeAt(v.Pos) > 0.01f) { Hull(v.Pos, top, v.Heading, 0.5f * w, 8, 1f); DrawHull(true, 0.85f * v.Vis, ec, v.Color.ToVector3() * beam, ui); }
			}
			device.DepthStencilState = DepthStencilState.None; device.BlendState = blend;
			Flush("Line");                                                    // 潛艇邊線

			// 漂浮的塵點（網頁 260 顆，繞桌心慢慢轉）與開機時往上冒的光點：深度測試，會被地形擋
			device.DepthStencilState = DepthStencilState.DepthRead;
			float dot = Math.Max(0.0012f, 1.1f * dist / scale), rot = t * 0.03f, cr = MathF.Cos(rot), sr = MathF.Sin(rot);
			var dustColor = Al(new Color(159, 232, 224), 0.35f);
			for (int i = 0; i < Dust.Length; i++)
			{
				Vector3 d = Dust[i]; float x = d.X * cr + d.Z * sr, z = -d.X * sr + d.Z * cr;
				Glow(new Vector3(x, d.Y * W / Radius, z), dot, dustColor);
			}
			if (BootAge > 0.08f && BootAge < 1.3f)
			{
				float a = BootAge, k = Math.Min(1f, (a - 0.08f) / 0.42f), eb = 1f - MathF.Pow(1f - k, 3f), rr = Math.Max(0.001f, 0.8f * eb), hh = Top * (0.4f + Math.Min(1f, (a - 0.08f) / 0.9f)) * 1.1f, f = Math.Min(1f, (1.3f - a) / 1f);
				var bc = Al(new Color(76, 200, 255), f);
				for (int i = 0; i < Rise.Length; i++)
				{
					Vector4 rq = Rise[i]; float y = ((rq.W + (a - 0.08f) * rq.Z) % 1f) * hh;
					Glow(new Vector3(MathF.Cos(rq.X) * rq.Y * rr, y / Radius, MathF.Sin(rq.X) * rq.Y * rr), dot * 1.5f, bc);
				}
			}
			Flush("Ring");

			// 航線：虛線（每條 24 段，跟所在站點相連的會往外流）＋里程刻度（每道＝官方 60 單位）
			device.DepthStencilState = DepthStencilState.None; device.BlendState = blend;
			float px = pxR * Push / Radius, dash = Math.Max(0.75f, 0.022f * W * px * 0.6f), tick = Math.Max(0.9f, 0.03f * W * px * 0.6f);
			foreach (Route r in Routes2)
			{
				// 照網頁：走過的路＝綠色實線、現在能走＝金色流動、其他＝灰色細虛線；粗細照畫面像素定，拉遠也不會細到看不見
				Color rc = r.Passed ? Al(new Color(128, 206, 175), 0.8f) : r.On ? Al(new Color(232, 204, 140), 0.92f) : Al(new Color(147, 167, 163), 0.42f), tc = Al(new Color(232, 204, 140), 0.95f);
				float fl = r.On && !r.Passed ? t * 0.6f % 1f : 0f; float pl = 0f; for (int pk = 1; pk < r.Path.Length; pk++) { pl += Vector2.Distance(r.Path[pk - 1], r.Path[pk]); }
				int n = Math.Clamp((int)MathF.Round(pl / (0.34f * W)), 4, 160);   // 虛線每一段一樣長（照網頁 0.17 單位、間隔一樣長），不再有的長有的短
				float rw = Math.Max(0.06f * W * px, (r.Passed ? 4.6f : 3.2f) * ui),   /* 粗細照網頁原本的樣子：每種航線一樣粗（網頁 0.022 單位）。這裡的寬度是半寬，線的著色中間實、兩邊柔光，看得到的部分約是它的 0.42 倍；以前只給 0.6 倍的 0.022 單位當半寬，所以細到看不見。拉遠時最少留 1.3 像素 */ half = (r.Passed ? 1.04f : 0.5f) * 0.5f;
				bool cov = CoverPaths.Count > 0 && CoverPaths.Contains(r.Path); float cvr = Math.Max(0.05f * W, pl / 24f * 0.6f);   // 路徑線的點每隔航線長度的 1/24 一個
				for (int i = 0; i < n; i++)
				{
					float u = (i + 0.25f + r.Flow * fl) / n; u -= MathF.Floor(u);
					float ua = Math.Max(r.CutA, u - half / n), ub = Math.Min(1f - r.CutB, u + half / n);
					if (ub <= ua || (!r.On && !r.Passed && ub - ua < 0.7f * half / n)) { continue; }   // 整段在圖示裡，或灰線切剩一小點：不畫
					Vector2 c = PathAt(r.Path, (ua + ub) * 0.5f); if (!Shown(c) || (cov && CoverHit(c, cvr))) { continue; }
					Line(Project(PathAt(r.Path, ua), top), Project(PathAt(r.Path, ub), top), rw, rc);
				}
				float lr = r.Length / 60f; int nt = Math.Max(1, (int)MathF.Floor(lr - 1e-4f));
				for (int k = 0; r.On && k < nt && lr > 0f; k++)       // 里程刻度只畫在現在能走的航線上
				{
					float u = Math.Min(0.999f, (k + 1) / lr); if (u < r.CutA || u > 1f - r.CutB) { continue; } Vector2 c = PathAt(r.Path, u); if (!Shown(c)) { continue; }
					Vector2 d = PathAt(r.Path, Math.Min(1f, u + 0.02f)) - c; if (d.LengthSquared() < 1e-6f) { continue; }
					d = Vector2.Normalize(new Vector2(-d.Y, d.X)) * 0.13f * w;
					Line(Project(c - d, top), Project(c + d, top), rw, tc);
				}
			}
			Flush("Line");

			// 站點：地面的圈（一般＝固定細圈＋擴散圈；任務／事件／遭襲＝兩道粗擴散圈）、地面光點、立柱
			foreach (Station st in stations)
			{
				float v = EdgeAt(st.Pos) * BornAt(st.Pos); if (v <= 0f) { continue; }
				float g = GroundAt(st.Pos) + 1f; Color c = st.Color; c.A = (byte)(v * 255f);
				float dim = st.Dim > 0f ? st.Dim : st.On ? 0.82f : 0.42f;
				if (st.Kind >= 2 && !st.Minimal) { Ring(st.Pos, g, 1.32f * w * (1f + st.Pop), c, st.Kind); Glow(st.Pos, g, 0.225f * w, Al(st.Color, v * (st.Kind == 4 ? 0.7f + 0.3f * MathF.Sin(t * 7f) : 1f))); }
				else if (st.Kind >= 2) { Ring(st.Pos, g, 1.32f * w * (1f + st.Pop), Al(st.Color, v * 0.42f), 8); Glow(st.Pos, g, 0.225f * w, Al(st.Color, v * 0.5f)); }   // 極簡標記：不動的細圈＋小光點
				else if (st.On) { Ring(st.Pos, g, 1.32f * w * (1f + st.Pop), c, 1); Glow(st.Pos, g, 0.31f * w, Al(st.Color, v * 0.82f)); }                        // 所在站、現在能去的站：有擴散圈
				else { Ring(st.Pos, g, 1.32f * w * (1f + st.Pop), Al(st.Color, v * dim * Fine(st.Pos, g, 0.018f * w)), 8); Glow(st.Pos, g, 0.31f * w, Al(st.Color, v * dim)); }   // 其他站點：不動的細圈
			}
			Flush("Ring");
			foreach (Station st in stations)                                   // 立柱：跟腳下圈圈同色，啟動時從地面長上去
			{
				float bn = BornAt(st.Pos), a = EdgeAt(st.Pos); if (a * bn <= 0f) { continue; }
				float g = GroundAt(st.Pos) + 1f; Color c = st.Color;
				float dim = st.Dim > 0f ? st.Dim : st.On ? 0.82f : 0.42f;
				c.A = (byte)((st.Kind >= 2 ? a * bn * (st.Minimal ? 0.4f : 0.9f) : MathHelper.Clamp(a * dim * bn * (st.On ? 1.5f : 1.1f), 0f, 1f)) * 255f);
				Line(Project(st.Pos, g), Project(st.Pos, MathHelper.Lerp(g, st.Foot > 0f ? Math.Max(g, Math.Min(st.Foot, top - 12f * K)) : top - 12f * K, bn)), st.On || (st.Kind >= 2 && !st.Minimal) ? 4.9f * ui : MathHelper.Clamp(0.0606f * w * PixelsPerMap(st.Pos, top), 1.6f * ui, 4.9f * ui), c, 1f, 1f);   /* 粗細照網頁（直徑 .026 單位），拉遠會跟著變細；所在站、現在能去的站、展開的任務站維持原本的粗細 */
			}
			Flush("Line");

			// 潛艇的光暈、正下方的桌面光點和細線（最上層）
			if (subOn)
			{
				float g = GroundAt(sub) + 1.5f;                               // 貼在潛艇正下方的地面：掃描線從這點出發，才不會跟地形斷開
				Glow(sub, sh, 1.2f * w, Al(new Color(143, 216, 204), 0.16f));
				Ring(sub, g, 0.35f * w, new Color(143, 230, 214), 5);
				Flush("Ring");
				Line(Project(sub, g), Project(sub, sh - 0.1f * w), 1.1f * ui, Al(new Color(143, 230, 214), 0.55f), 1f, 1f);   // 細線只從地面光點連到潛艇
			}
			Flush("Line");
			device.SetRenderTarget(null);
			Bloom(tw, th);
		}
		finally
		{
			quadCount = 0; triCount = 0; device.Textures[0] = null; device.Textures[1] = null;
			if (oldTargets.Length == 0) { device.SetRenderTarget(null); } else { device.SetRenderTargets(oldTargets); }
			device.ScissorRectangle = oldScissor; device.BlendState = oldBlend; device.DepthStencilState = oldDepth; device.RasterizerState = oldRaster; device.SamplerStates[0] = oldS0 ?? SamplerState.LinearWrap; device.SamplerStates[1] = oldS1 ?? SamplerState.LinearWrap;
		}
		if (chunks.Count > 160)
		{
			var old = new List<(int, int)>(); foreach (var p in chunks) { if (p.Value.Used < frame - 600) { old.Add(p.Key); } }
			foreach ((int, int) k in old) { chunks[k].Buffer.Dispose(); chunks.Remove(k); }
		}
	}

	// ───── 底部介面：戰役進度線、方位儀、漸層底 ─────
	private RenderTarget2D hud;
	internal Texture2D Hud => hud;
	internal static float HudHeight(float ui, float ticker) => MathF.Ceiling(ticker + 209f * ui);
	internal static readonly Color[] ZoneColors = { new Color(90, 168, 208), new Color(79, 176, 176), new Color(79, 138, 203), new Color(110, 114, 204), new Color(208, 122, 74) };   // 網頁五區色
	internal static float Reveal, DialShift;                                // 播報員露出多少、方位儀往右讓多少（0～1）
	internal static bool WithEmblem;                                        // 新聞前面有派系標誌時不畫圓點
	internal static Vector2 DialCenter(float ui, float line) => new Vector2(MathHelper.Lerp(92f, BaReporter.Left + BaReporter.Size + 84f, DialShift) * ui, line - 86f * ui);
	internal const float DialRadius = 54f;

	private void Fill(float x0, float x1, float y0, float y1, Color color, float a00, float a10, float a01, float a11)
	{
		Quad(new Vector3(x0, y0, 0f), new Vector3(x1, y0, 0f), new Vector3(x0, y1, 0f), new Vector3(x1, y1, 0f), color, new Vector2(0f, a00), new Vector2(0f, a10), new Vector2(0f, a01), new Vector2(0f, a11));
	}

	private static Color Tint(Vector3 c, float alpha) => new Color(Math.Min(c.X, 1f), Math.Min(c.Y, 1f), Math.Min(c.Z, 1f)) { A = (byte)(MathHelper.Clamp(alpha, 0f, 1f) * 255f) };

	internal void RenderHud(int width, float ticker, float ui, float mapWidth, Vector2 sub)
	{
		int height = (int)HudHeight(ui, ticker); float line = height - ticker;
		if (hud == null || hud.IsDisposed || hud.Width != width || hud.Height != height)
		{
			hud?.Dispose(); hud = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color, DepthFormat.None, Quality < 2 ? 4 : 0, RenderTargetUsage.DiscardContents);
		}
		RenderTargetBinding[] oldTargets = device.GetRenderTargets(); Rectangle oldScissor = device.ScissorRectangle; SamplerState oldS0 = device.SamplerStates[0], oldS1 = device.SamplerStates[1];   // 取樣器也要還原：我們的著色器會把 0、1 號設成夾邊，官方的水面著色器靠 1 號維持「重複」，而且只在視線效果開著時才自己設回去
		BlendState oldBlend = device.BlendState; DepthStencilState oldDepth = device.DepthStencilState; RasterizerState oldRaster = device.RasterizerState;
		try
		{
			device.SetRenderTarget(hud); device.Clear(Color.Transparent);
			device.RasterizerState = noCull; device.BlendState = blend; device.DepthStencilState = DepthStencilState.None;
			Set("Ping", 0.42f, PingStrength, width, height);
			var dark = new Color(1, 6, 9); Vector2 dial = DialCenter(ui, line); float r = DialRadius * ui;
			// 底：地形慢慢沉進暗處；左下角方位儀後面再暗一點
			Fill(0f, width, 0f, line, dark, 0f, 0f, 0.62f, 0.62f);
			Fill(0f, width, line, height, dark, 0.62f, 0.62f, 0.86f, 0.86f);
			// 方位儀裡的掃描殘影
			const int fan = 26;
			for (int i = 0; i < fan; i++)
			{
				float a = sweep + Yaw - i * 0.075f, b = a - 0.075f; var ca = new Vector3(dial, 0f);
				float ia = MathF.Pow(1f - i / (float)fan, 1.6f) * 0.75f, ib = MathF.Pow(1f - (i + 1) / (float)fan, 1.6f) * 0.75f;
				Quad(ca, ca, new Vector3(dial + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r * 0.80f, 0f), new Vector3(dial + new Vector2(MathF.Cos(b), MathF.Sin(b)) * r * 0.80f, 0f),
					new Color(70, 160, 148, 190), new Vector2(0f, ia * 0.5f), new Vector2(0f, ib * 0.5f), new Vector2(0f, ia), new Vector2(0f, ib));
			}
			Flush("Fill");

			Vector2 At(float a, float d) => dial + new Vector2(MathF.Cos(a), MathF.Sin(a)) * d;
			Color rim = new Color(154, 216, 204, 225), soft = new Color(154, 216, 204, 105);
			for (int i = 0; i < 72; i++)
			{
				float a = i * MathHelper.TwoPi / 72f, b = (i + 1) * MathHelper.TwoPi / 72f;
				Line(At(a, r), At(b, r), 4.2f * ui, rim); Line(At(a, r * 0.80f), At(b, r * 0.80f), 2.8f * ui, soft);
				if (i % 2 == 0) { Line(At(a, r * 0.40f), At(b, r * 0.40f), 2.8f * ui, soft); }
			}
			for (int i = 0; i < 48; i++)
			{
				float a = i * MathHelper.TwoPi / 48f + Yaw; bool major = i % 12 == 0, mid = i % 4 == 0;
				Line(At(a, r * (major ? 0.80f : mid ? 0.87f : 0.92f)), At(a, r * 0.985f), (major ? 3.6f : 2.8f) * ui, major ? new Color(214, 240, 233, 240) : mid ? new Color(154, 216, 204, 165) : soft);
			}
			Color gold = new Color(232, 204, 140, 235);   // 外圈不再畫指地圖上方的金色三角：改由歐羅巴之眼指向終點（每格直接畫在畫面上，見 BaSonarMap.DrawEye）
			Line(dial, At(sweep + Yaw, r * 0.80f), 3.4f * ui, new Color(170, 235, 222, 235), 0.4f, 1f);
			Line(dial - new Vector2(2.2f * ui, 0f), dial + new Vector2(2.2f * ui, 0f), 4.5f * ui, new Color(214, 240, 233, 230));

			// 戰役進度線（照網頁）：100 段、海域色（五區）、看得到的範圍用亮白粗線，兩端淡出，沒有刻度
			float x0 = 24f * ui, x1 = width - 24f * ui, span = x1 - x0; float X(float map) => x0 + span * MathHelper.Clamp(map / mapWidth, 0f, 1f);
			const int parts = 100; float seeA = HudSeeA, seeB = HudSeeB;
			for (int i = 0; i < parts; i++)
			{
				float ma = mapWidth * i / parts, mb = mapWidth * (i + 1) / parts, edge = Math.Min(1f, Math.Min(i + 1, parts - i) / 9f);
				bool seen = mb > seeA && ma < seeB; int z = Math.Clamp((int)MathF.Round(BiomeIndex((ma + mb) * 0.5f)), 0, 4);
				Color c = Radiation && mb / mapWidth < RadiationX ? new Color(RadiationColor) : seen ? new Color(211, 242, 234) : ZoneColors[z];
				c.A = (byte)((seen ? 1f : 0.6f) * edge * 255f);
				Line(new Vector2(X(ma), line), new Vector2(X(mb) + 0.5f, line), (seen ? 2f : 1.3f) * 1.6f * ui, c);
			}
			float v = X(HudFocusX); Color white = new Color(214, 240, 233, 235);
			Line(new Vector2(v, line - 5f * ui), new Vector2(v - 5f * ui, line - 13f * ui), 3.2f * ui, white); Line(new Vector2(v, line - 5f * ui), new Vector2(v + 5f * ui, line - 13f * ui), 3.2f * ui, white); Line(new Vector2(v - 5f * ui, line - 13f * ui), new Vector2(v + 5f * ui, line - 13f * ui), 3.2f * ui, white);
			float m = X(sub.X);
			Line(new Vector2(m, line - 7f * ui), new Vector2(m, line + 7f * ui), 4.6f * ui, gold);
			// 新聞標題前的指示燈
			if (Reveal > 0.01f)                                                       // 影像畫面的兩個上角，跟著頂端收放
			{
				float l = BaReporter.Left * ui, t = line - BaReporter.Size * ui * Reveal, s = BaReporter.Size * ui, c = 16f * ui; var edge = new Color(154, 216, 204, 170);
				Line(new Vector2(l, t), new Vector2(l + c, t), 2.8f * ui, edge); Line(new Vector2(l, t), new Vector2(l, t + c), 2.8f * ui, edge);
				Line(new Vector2(l + s, t), new Vector2(l + s - c, t), 2.8f * ui, edge); Line(new Vector2(l + s, t), new Vector2(l + s, t + c), 2.8f * ui, edge);
			}
			float lampY = line + ticker * 0.5f, lamp = 0.55f + 0.45f * MathF.Sin(time * 2.6f);
			var lampColor = new Color(236, 150, 108) { A = (byte)(100f + 155f * lamp) };
			for (int i = 0; i < 12 && !WithEmblem; i++)                             // 沒有記者（沒有派系標誌）時才用的圓點
			{
				float a = i * MathHelper.TwoPi / 12f, b = (i + 1) * MathHelper.TwoPi / 12f; var at = new Vector2(31f * ui, lampY);
				Vector2 O(float t, float d) => at + new Vector2(MathF.Cos(t), MathF.Sin(t)) * d * ui;
				Line(O(a, 1.2f), O(b, 1.2f), 4.5f * ui, lampColor); Line(O(a, 5.5f), O(b, 5.5f), 2.4f * ui, new Color(236, 150, 108, 120));
			}
			Flush("Line");
		}
		finally
		{
			quadCount = 0;
			if (oldTargets.Length == 0) { device.SetRenderTarget(null); } else { device.SetRenderTargets(oldTargets); }
			device.ScissorRectangle = oldScissor; device.BlendState = oldBlend; device.DepthStencilState = oldDepth; device.RasterizerState = oldRaster; device.SamplerStates[0] = oldS0 ?? SamplerState.LinearWrap; device.SamplerStates[1] = oldS1 ?? SamplerState.LinearWrap;
		}
	}

	public void Dispose() { ClearTerrain(); ReleaseTargets(); effect.Dispose(); }
}
