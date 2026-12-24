using System;
using System.Collections.Generic;
using Barotrauma;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// DLC 傳送門選單開著時的地圖，和「目標在桌面外」的桌緣名牌（12-22，在網頁上測過；數值照網頁主檔的 GT）
// 只改地圖上畫的東西。能去哪裡、傳送本身、右邊的選單都是 DLC 自己的程式，一個都不碰：玩家只能傳到 DLC 准許的門（去過的、有捷徑的）
internal static partial class BaSonarMap
{
	// ───── 選單開著：任務、事件、遭襲的枝條全部收起來，只留有傳送門的站名（「避免跟事件等等枝條混淆」） ─────
	private static float gateV; private static double gateClock = -1; private static bool gateStale = true;   // gateV＝0 沒開、1 全開
	private static readonly Dictionary<Location, Color> gateNames = new Dictionary<Location, Color>();
	private static Location gateFor; private static double gateT0 = -9, gateSeen = -9;
	private static readonly Color GateLine = new Color(169, 200, 210), GateText = new Color(220, 235, 234);

	private static GUIComponent GatePanel() { try { return scPanel?.GetValue(null) is GUIComponent p && p.Visible ? p : null; } catch { return null; } }
	private static void StepGate(bool open, double clock)
	{
		float dt = gateClock < 0 ? 0f : (float)Math.Clamp(clock - gateClock, 0.0, 0.1); gateClock = clock;
		gateV += ((open ? 1f : 0f) - gateV) * (1f - MathF.Exp(-dt * 10f)); if (!open && gateV < 0.01f) { gateV = 0f; gateNames.Clear(); }
		gateStale = true;
	}
	// DLC 要在站點旁邊寫站名（黑底白字）：不讓它畫，記下是哪一站、什麼顏色，由我們畫成枝條字牌。
	// 名單每一張畫面重新記；選單關掉後 DLC 不再通知，留著最後一份讓它淡出
	private static bool ShortcutNamePrefix(Location location, Color textColor)
	{
		if (!drawing || view == null || location == null) { return true; }
		if (gateStale) { gateStale = false; gateNames.Clear(); }
		gateNames[location] = textColor; return false;
	}

	private static (string text, float units) NameText(string name)
	{
		CheckLabelLanguage(); string key = "站" + name; if (labelText.TryGetValue(key, out var r)) { return r; }
		string t = BaLeaveButton.Caps(labelFont, name); r = (t, labelFont.MeasureString(t).X / Math.Max(1f, labelFont.Size)); labelText[key] = r; return r;
	}
	private static float NameWidth(float units) => units * 54f + 44f;           // 畫布像素（跟任務字牌同一套排法，只是沒有前面的小三角形）
	private static void NameCard(SpriteBatch sb, Vector2 left, float k, string text, float units, Color col, float o)   // left＝底線的左端
	{
		Vector2 O = left - new Vector2(4f, 106f) * k; Plate(sb, O.X + 4f * k, O.Y + 22f * k, NameWidth(units) * k, 86f * k, 10f * k, new Color(2, 12, 16) * (0.85f * o));
		float sc = 54f * k / Math.Max(1f, labelFont.Size); Vector2 sz = labelFont.MeasureString(text) * sc;
		labelFont.DrawString(sb, text, new Vector2(O.X + 24f * k, O.Y + 66f * k - sz.Y * 0.5f), col * o, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
	}
	private static void DrawGateNames(SpriteBatch sb, Vector2 at, float ui, float k, float dg)
	{
		if (gateV <= 0.01f) { return; }
		foreach (var (l, c0) in gateNames)
		{
			if (!Vis(l)) { continue; }
			Vector2 real = D(l); float o = gateV * view.EdgeAt(real) * view.BornAt(real); if (o <= 0.02f) { continue; }
			float K = view.PinScale, un = (l == shownHere ? 1.5f : 1.25f) * K * NewsPose(l).scale, hx = (un * 0.36f + 0.04f * K) * SonarView.W * view.PixelsPerMap(real, view.TopH);
			Vector2 A = at + view.Project(real, view.TopH + 0.1f * SonarView.W * K) + new Vector2(hx, -hx), B = A + new Vector2(dg, -dg);
			var (text, units) = NameText(l.DisplayName?.Value ?? ""); Color c = IsMine(l) ? OwnColor(l) : c0; bool plain = c.R > 250 && c.G > 250 && c.B > 250;   // DLC 給白色＝一般站；玩家自己的哨站給站點的顏色
			NameCard(sb, B, k, text, units, plain ? GateText : c, o); Branch(sb, A, B, B + new Vector2(NameWidth(units) * k, 0f), 3.2f * ui, plain ? GateLine : c, o);
		}
	}

	// ───── 目標在桌面外：桌緣亮一小段，細線接名牌，直接寫是誰（取代實心三角形；選第 4-3 款） ─────
	private struct RimHint { internal Vector2 P; internal Color C; internal bool Flash, Gate; internal string Name; }
	private static readonly List<RimHint> rimHints = new List<RimHint>();
	private static readonly List<Rectangle> rimBoxes = new List<Rectangle>();
	private static void DrawRim(SpriteBatch sb, Vector2 at, Rectangle rect, float ui, float k, float time)
	{
		if (rimHints.Count == 0 || view.BornAt(view.Focus) <= 0.99f) { return; }
		rimBoxes.Clear(); float right = GatePanel() is GUIComponent gp && gp.Rect.X > rect.Center.X ? gp.Rect.X : rect.Right;
		// 靠畫面外側的先放：名牌往外側長，後放的往上讓的時候，細線才不會穿過別人的字
		if (rimHints.Count > 1) { float Side(RimHint h) { Vector2 d = h.P - view.Focus; return d.LengthSquared() < 1e-6f ? 0f : Math.Abs(view.Project(view.Focus + Vector2.Normalize(d) * view.Radius, 0f).X - rect.Width * 0.5f); } rimHints.Sort((x, y) => Side(y).CompareTo(Side(x))); }
		foreach (RimHint h in rimHints)
		{
			float al = (h.Gate ? 1f : 1f - gateV) * (h.Flash ? 0.55f + 0.45f * MathF.Sin(time * 6f) : 1f); if (al <= 0.02f) { continue; }
			Vector2 dv = h.P - view.Focus; if (dv.LengthSquared() < 1e-6f) { continue; } float th = MathF.Atan2(dv.Y, dv.X);
			Vector2 Q(float r, float a) => at + view.Project(view.Focus + new Vector2(MathF.Cos(a), MathF.Sin(a)) * view.Radius * r, 0f);
			var (text, units) = NameText(h.Name ?? ""); float tw = text.Length == 0 ? 14f * ui : NameWidth(units) * k, th2 = 86f * k;
			var (a, b, left, onRim) = RimPlace(Q(1.012f, th), Q(1.1f, th), tw, th2, new Rectangle(rect.X, rect.Y, (int)right - rect.X, rect.Height), ui, rimBoxes);
			if (tw + 48f * ui > right - rect.X) { continue; }                  // 放不下（畫面太窄）就不畫
			Vector2 near = new Vector2(left ? b.X - tw : b.X, b.Y);
			if (text.Length > 0) { NameCard(sb, near, k, text, units, h.Gate ? GateText : h.C, al); }
			foreach (var (w, q) in new[] { (4f, 0.10f), (2.2f, 0.16f), (1f, 0.9f) })
			{
				Color c = h.C * (q * al); float lw = w * 1.1f;
				if (onRim) { for (int i = 0; i < 4; i++) { GUI.DrawLine(sb, Q(1.012f, th - 0.05f + 0.025f * i), Q(1.012f, th - 0.025f + 0.025f * i), c, 0f, lw); } }
				GUI.DrawLine(sb, a, b, c, 0f, lw); GUI.DrawLine(sb, near, near + new Vector2(tw, 0f), c, 0f, lw);
			}
		}
	}
	// 名牌放哪裡：a＝桌緣上的點、b＝細線的另一頭（底線的起點）；left＝名牌往左長；onRim＝桌緣在畫面裡。桌緣不在畫面裡就貼著畫面邊；跟前面的名牌重疊就往外讓一層
	private static (Vector2 a, Vector2 b, bool left, bool onRim) RimPlace(Vector2 a, Vector2 b, float wide, float high, Rectangle area, float ui, List<Rectangle> taken)
	{
		float m = 18f * ui; bool onRim = a.X > area.X + m && a.X < area.Right - m && a.Y > area.Y + m && a.Y < area.Bottom - 60f * ui;
		if (!onRim)
		{
			a = new Vector2(MathHelper.Clamp(a.X, area.X + m, Math.Max(area.X + m, area.Right - m)), MathHelper.Clamp(a.Y, area.Y + m + 40f * ui, Math.Max(area.Y + m + 40f * ui, area.Bottom - 70f * ui)));
			Vector2 v = area.Center.ToVector2() - a; b = a + (v.LengthSquared() > 1f ? Vector2.Normalize(v) : Vector2.UnitX) * 24f * ui;
		}
		bool left = b.X < a.X; if (!left && b.X + wide > area.Right - m) { left = true; } if (left && b.X - wide < area.X + m) { left = false; }
		bool up = b.Y <= area.Center.Y; Rectangle box = default;
		for (int i = 0; i < 8; i++)
		{
			box = new Rectangle((int)(left ? b.X - wide : b.X), (int)(b.Y - high), (int)wide, (int)(high + 4f * ui)); bool hit = false;
			foreach (Rectangle o in taken) { if (o.Intersects(box)) { hit = true; b.Y = up ? o.Y - 5f * ui : o.Bottom + high + 3f * ui; break; } }
			if (!hit) { break; }
		}
		taken.Add(box); return (a, b, left, onRim);
	}
}
