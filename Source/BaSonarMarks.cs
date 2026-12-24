using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 照網頁的站點標記、官方圖示的顏色與大小、移動中的派系潛艇、滑鼠航線。全部只在大地圖畫的那一刻生效，存檔不動。
internal static partial class BaSonarMap
{
	// ───── 站點標記：任務（青綠）、事件（橘，官方紅色驚嘆號＝站點類型剛改變）、遭襲（紅，移動中攻擊潛艇的目的地） ─────
	// Tint＝任務的顏色（原版任務青綠；DLC、模組的任務照它們自己的顏色）；Story＝有人指派你去那一站的故事任務：離多遠字牌都展開（不在桌面上時不畫桌緣箭頭：12-22，滾輪拉遠就看得到）
	private sealed class Mark { internal int Kind; internal string Code; internal Mission Attack; internal Color Tint = MissionColor; internal bool Story; }
	private static readonly Dictionary<Location, Mark> marks = new Dictionary<Location, Mark>();
	private static double marksAt = -99; private static Location marksFor;
	private static readonly Color MissionColor = new Color(63, 216, 192), EventColor = new Color(242, 182, 58), AttackColor = new Color(242, 74, 58);
	private static readonly Color CurColor = new Color(207, 237, 230), NearColor = new Color(232, 204, 140), SeenColor = new Color(127, 181, 172), UnseenColor = new Color(159, 176, 173);   // 所在、現在能去、去過、沒去過（照原版：沒去過的圖示是白的）

	private static bool IsMoving(Mission m) => m?.Prefab != null && m.Prefab.TimeLimitWorldSteps > 0;
	private static bool IsAttack(Mission m) => IsMoving(m) && m.Prefab.Type.Value != null && m.Prefab.Type.Value.Contains("attack", StringComparison.OrdinalIgnoreCase);
	// 「玩家的站點」：DLC 的玩家哨站（站點類型有 ShowOffScreenIndicator），或玩家目前投靠的陣營（聲望最高的那個）的站點
	private static bool IsPlayers(Location l) { try { return l != null && ((l.Type?.ShowOffScreenIndicator ?? false) || (l.Faction != null && Faction.GetPlayerAffiliationStatus(l.Faction) == FactionAffiliation.Positive)); } catch { return false; } }
	private static bool HitsPlayer(Mission m) => IsAttack(m) && IsPlayers(m.Destination);          // 衝著玩家來的攻擊：才標紅、才掛「遭襲」；NPC 互打照陣營色
	private static bool Flashes(Mission m) => m?.Prefab != null && m.Prefab.PulsateMapIcon;         // 官方任務圖示設了 pulsate 的才閃（不寫死任務名稱）

	// 一秒最多算一次（任務只在回合之間變）
	private static void UpdateMarks(Map m, Location here)
	{
		double now = Timing.TotalTime; if (marksFor == here && now - marksAt < 1.0) { return; }
		marksAt = now; marksFor = here; marks.Clear(); int nm = 0, ne = 0, na = 0;
		foreach (LocationConnection c in m.Connections)
		{
			foreach (Map.MissionIcon icon in c.MissionIcons)
			{
				Mission ms = icon.Mission; if (!HitsPlayer(ms)) { continue; }
				Location d = ms.Destination; if (d == null || marks.ContainsKey(d)) { continue; }
				marks[d] = new Mark { Kind = 4, Code = "A-" + (++na), Attack = ms };
			}
		}
		Location current = m.CurrentLocation;
		foreach (Location l in m.Locations)
		{
			if (marks.ContainsKey(l)) { continue; }
			if (l.TimeSinceLastTypeChange < 3 && !string.IsNullOrEmpty(l.LastTypeChangeMessage) && m.generationParams.TypeChangeIcon != null) { marks[l] = new Mark { Kind = 3, Code = "E-" + (++ne) }; continue; }
			if (HasMission(m, l, current, here, out Color tint, out bool story)) { marks[l] = new Mark { Kind = 2, Code = "M-" + (++nm), Tint = tint, Story = story }; }
		}
	}

	// 跟官方任務泡泡同一個條件；顏色也照官方的規則：有不是原版的任務（DLC、模組）就用那個內容包自己的顏色
	// 故事任務（story）：任務就在那一站、而且出現機率是 0（不會隨機刷出來，只有劇情或人物會指派；原版和 DLC 都這樣設定，多人連線時每個人也都讀得到，不用列清單）
	private static bool HasMission(Map m, Location l, Location current, Location here, out Color tint, out bool story)
	{
		tint = MissionColor; story = false; bool any = false, packed = false;
		if (current == null || l == current || m.generationParams.MissionIcon == null) { return false; }
		if (current == here) { foreach (Mission ms in current.AvailableMissions) { if (ms.Prefab.ShowInMenus && ms.Locations.Contains(l)) { any = true; Tint(ms, ref tint, ref packed); } } }
		foreach (Mission ms in l.AvailableMissions)
		{
			if (!ms.Prefab.ShowInMenus || ms.Locations[0] != ms.Locations[1]) { continue; }
			any = true; Tint(ms, ref tint, ref packed); if (ms.Prefab.Commonness <= 0) { story = true; }
		}
		return any;
		static void Tint(Mission ms, ref Color c, ref bool done)
		{
			if (done || ms.Prefab.ContentPackage is not ContentPackage p || p == GameMain.VanillaContent) { return; }
			c = PackTint(p.GetAccentColor()); done = true;
		}
	}
	// 內容包自己的顏色；跟我們的任務青綠太像、分不出來時（DLC 的 #7EF2FF 就是）改用紫色（12-22 選的）
	private static readonly Color PackColor = new Color(183, 155, 255);
	private static Color PackTint(Color c)
	{
		int r = c.R - MissionColor.R, g = c.G - MissionColor.G, b = c.B - MissionColor.B;
		return r * r + g * g + b * b < 110 * 110 ? PackColor : new Color(c.R, c.G, c.B);
	}

	// 滑鼠移到字牌上時顯示的官方說明（照官方泡泡和任務圖示的寫法）
	private static RichString MarkTip(Map m, Location l, Mark mk)
	{
		if (mk.Kind == 3) { return RichString.Rich(l.LastTypeChangeMessage); }
		if (mk.Kind == 4 && mk.Attack != null) { return RichString.Rich(MissionTip(mk.Attack)); }
		Location current = m.CurrentLocation; var names = new List<string>();
		if (current != null) { foreach (Mission ms in current.AvailableMissions) { if (ms.Prefab.ShowInMenus && ms.Locations.Contains(l)) { names.Add("- " + ms.NameWithContentPackage.NestedStr.Value.Replace("\n", " ")); } } }
		foreach (Mission ms in l.AvailableMissions) { if (ms.Prefab.ShowInMenus && ms.Locations[0] == ms.Locations[1]) { string n = "- " + ms.NameWithContentPackage.NestedStr.Value.Replace("\n", " "); if (!names.Contains(n)) { names.Add(n); } } }
		return RichString.Rich($"‖color:{GUIStyle.TextColorBright.Value.ToStringHex()}‖{TextManager.Get("mission").Value}‖color:end‖\n" + string.Join('\n', names));
	}

	private static string MissionTip(Mission ms)
	{
		string s = ms.Name.Value; Location d = ms.Destination;
		if (d != null) { s += "\n" + TextManager.GetWithVariable("missiontooltip.destination", "[location]", d.DisplayName).Value; }
		if (ms.Prefab.ShowArrivalTime && ms.GetWorldStepsUntilDestinationReached() is int steps)
		{
			steps = Math.Max(steps - CampaignMode.GetElapsedWholeWorldStepsInCurrentRound(), 0);
			s += "\n" + (steps > 0 ? TextManager.GetWithVariable("missionmapicon.arrivingin", "[time]", TextManager.GetWithVariable(steps == 1 ? "timeonmission.valuesingular" : "timeonmission.valueplural", "[worldsteps]", steps.ToString())).Value : TextManager.Get("missionmapicon.arrivingin0").Value);
		}
		return s;
	}

	// ───── 畫面上的字牌、移動潛艇（RenderView 時收集，DrawHud 時畫） ─────
	private struct LabelItem { internal Location L; internal Mark M; internal Vector2 Pos; internal float V, Units; }
	private struct TravelItem { internal Mission Ms; internal Location From, To; internal Vector2 Pos; internal float U, Vis; internal Color Col; internal bool Attack; internal string Code; }
	private static readonly List<LabelItem> labels = new List<LabelItem>();
	private static readonly List<TravelItem> travels = new List<TravelItem>();
	private static readonly HashSet<Sprite> movingIcons = new HashSet<Sprite>();   // 移動中潛艇的官方圖示（不畫，由全息模型取代）
	private static readonly Dictionary<LocationConnection, Vector2[]> paths = new Dictionary<LocationConnection, Vector2[]>();

	private static Vector2[] PathOf(LocationConnection c)
	{
		if (!paths.TryGetValue(c, out Vector2[] p))
		{
			Vector2 a = D(c.Locations[0]), b = D(c.Locations[1]); p = new Vector2[48];             // 淺淺的弧（順著 S 形的走向）；站點的位置已經調到「圖示距離＝航程」，線最多只比直線長 3%
			for (int j = 0; j < 48; j++) { p[j] = layout != null ? layout.Curve(a, b, Van(c.Locations[0]), Van(c.Locations[1]), j / 47f) : Vector2.Lerp(a, b, j / 47f); }
			paths[c] = p;
		}
		return p;
	}
	// 從 a 往 b 走 t（0～1）的位置
	private static Vector2 Along(Location a, Location b, float t)
	{
		foreach (LocationConnection c in a.Connections)
		{
			if ((c.Locations[0] == a ? c.Locations[1] : c.Locations[0]) != b) { continue; }
			return SonarView.PathAt(PathOf(c), c.Locations[0] == a ? t : 1f - t);
		}
		return Vector2.Lerp(D(a), D(b), t);
	}

	private static bool RouteShown(Map m, LocationConnection c) => Vis(c.Locations[0]) && Vis(c.Locations[1]);

	private static SonarView.Route RouteOf(LocationConnection c, Location here, float length)
	{
		Location a = c.Locations[0], b = c.Locations[1]; Vector2[] path = PathOf(c);
		return new SonarView.Route { Path = path, On = a == here || b == here, Passed = c.Passed, Flow = a == here ? 1 : b == here ? -1 : 0, Length = length, CutA = RouteCut(a, path, false), CutB = RouteCut(b, path, true) };
	}

	private static void Collect(Map m, CampaignMode campaign, Location here, Location selected)
	{
		UpdateMarks(m, here);
		// 上一格畫過潛艇路徑線的航線段：交給立體層，那幾段的靜態虛線不畫
		view.CoverPaths.Clear(); view.CoverPts.Clear();
		foreach (Vector2[] cp in coverPaths) { view.CoverPaths.Add(cp); }
		view.CoverPts.AddRange(coverPts); coverPaths.Clear(); coverPts.Clear();
		// 航線
		view.Routes2.Clear();
		foreach (LocationConnection c in m.Connections)
		{
			if (!RouteShown(m, c)) { continue; }                                // 兩端的站點都看得到才畫（照網頁）
			view.Routes2.Add(RouteOf(c, here, c.Length));
		}
		// 桌外提示：衝著玩家來的潛艇在桌面外時，桌緣亮一小段、掛名牌（原版是在螢幕左右兩側放圖示）。玩家自己的哨站不掛：滾輪拉遠就看得到，一直掛在角落只是干擾
		rimHints.Clear(); EnsureShortcutPatch(); StepGate(GatePanel() != null, Timing.TotalTime);
		try
		{
			foreach (LocationConnection c in m.Connections)
			{
				if (!RouteShown(m, c)) { continue; }                                // 迷霧外（航線兩端有一端還沒探到）的潛艇不提示：玩家不知道那邊存在（照網頁）
				foreach (Map.MissionIcon icon in c.MissionIcons)
				{
					Mission ms = icon.Mission; if (!HitsPlayer(ms) || ms.Locations == null || ms.Locations.Length < 2) { continue; }
					Location from = ms.Locations[0], to = ms.Locations[1]; if (from == null || to == null || from == to) { continue; }
					Vector2 hp = Along(from, to, MathHelper.Lerp(0.15f, 0.85f, icon.PositionBetweenLocations));
					if (view.EdgeAt(hp) <= 0f) { rimHints.Add(new RimHint { P = hp, C = new Color(245, 105, 105), Flash = Flashes(ms), Name = ms.Destination != null && marks.TryGetValue(ms.Destination, out Mark am) ? "[" + am.Code + "]" : null }); }
				}
			}
			// DLC 傳送門選單正指著的目的地不在桌面上：桌緣名牌
			if (ShortcutTarget() is Location st && view.EdgeAt(D(st)) <= 0f) { rimHints.Add(new RimHint { P = D(st), C = TargetColor, Gate = true, Name = st.DisplayName?.Value }); }
		}
		catch { }
		// 移動中的派系潛艇：只畫全息模型（官方的潛艇圖示不畫，不再重疊）
		view.Travelers.Clear(); travels.Clear(); movingIcons.Clear();
		foreach (LocationConnection c in m.Connections)
		{
			if (!RouteShown(m, c)) { continue; }
			foreach (Map.MissionIcon icon in c.MissionIcons)
			{
				Mission ms = icon.Mission; if (!IsMoving(ms) || ms.Locations == null || ms.Locations.Length < 2) { continue; }
				Location from = ms.Locations[0], to = ms.Locations[1]; if (from == null || to == null || from == to) { continue; }
				float u = MathHelper.Lerp(0.15f, 0.85f, icon.PositionBetweenLocations);
				Vector2 p = Along(from, to, u), q = Along(from, to, Math.Min(1f, u + 0.02f));
				float vis = view.EdgeAt(p) * Math.Min(view.BornAt(D(from)), view.BornAt(D(to))); if (vis <= 0.01f) { continue; }
				if (ms.Prefab.MapIcon != null) { movingIcons.Add(ms.Prefab.MapIcon); }
				Color col = ms.Prefab.MapIconColor;
				if (col == Color.White && ms is SubmarineEncounterMission se && !se.Faction.IsEmpty && campaign.GetFaction(se.Faction) is Faction f) { col = f.Prefab.IconColor; }
				bool atk = HitsPlayer(ms); if (atk) { col = new Color(245, 105, 105); }
				string code = atk && ms.Destination != null && marks.TryGetValue(ms.Destination, out Mark mk) ? mk.Code : null;
				view.Travelers.Add(new SonarView.Traveler { Pos = p, Heading = q - p, Color = col, Attack = atk, Flash = Flashes(ms), Vis = vis });
				travels.Add(new TravelItem { Ms = ms, From = from, To = to, Pos = p, U = u, Vis = vis, Col = col, Attack = atk, Code = code });
			}
		}
	}

	// ───── 原版圖示：照網頁染色、照透視縮放、桌緣外淡出、開機時從上方落下 ─────
	// 站點自己的顏色：原版、DLC、別的模組給什麼就用什麼（一般站綠、廢棄站和敵對站紅、玩家自己的哨站淺綠），不另外列清單（12-22：漏了也不會錯）
	private static readonly Color PlainColor = new Color(128, 206, 175);
	private static bool IsMine(Location l) => l?.Type?.ShowOffScreenIndicator ?? false;   // 玩家自己的哨站（DLC）
	private static Color OwnColor(Location l) => l.OverrideIconColor ?? (IsMine(l) && l.Type.SpriteColor == PlainColor ? Color.LightGreen : l.Type.SpriteColor);   // DLC 只在接管那一刻給淺綠，讀檔後就沒了：照站點類型補回來（不變暗）
	// 新聞站點的演出、派系小圖示：BaSonarIcons.cs
	private static Location shortLoc; private static float shortA = 1f, shortPx, shortBase, iconLastBase, iconLastRot; private static Vector2 shortPos;   // 最後一個真的畫出來的站點圖示（DLC 捷徑小門要貼在它右下角）。shortPx＝畫出來多大；shortBase＝不算所在站和滑鼠指到的放大（原版只放大站點圖示，傳送門和別的外掛拿到的大小不變；12-22：「原版的這三個圖標真的大小都一樣?」查出來的）
	private static int iconCursor, rectCursor; private static Location iconLast, iconHidden; private static float iconLastPx, iconLastA; private static Vector2 iconLastPos;
	private static readonly List<Vector2> savedScreen = new List<Vector2>();
	private static Vector2 mapRectAt;

	// 站點圖示與派系標誌（Map.Draw 裡的 Sprite.Draw 換成這個）
	private static bool markErrLogged;
	internal static void IconDraw(Sprite s, ISpriteBatch sb, Vector2 pos, Color c, float rot, float scale, SpriteEffects fx, float? depth)
	{
		try { IconDrawCore(s, sb, pos, c, rot, scale, fx, depth); }
		catch (Exception e) { if (!markErrLogged) { markErrLogged = true; Ba.MainMenu.BaLog.LogError("大地圖圖示出錯（照原版畫這個圖示）：" + e); } s.Draw(sb, pos, c, rot, scale, fx, depth); }   // 出錯不讓遊戲當機：只記一次，這個圖示照原版畫
	}
	// 站點圖示的大小（網頁單位）：所在站 1.5，其他一律 1.25（不再因為現在去不了就縮小）；開機長出來、剛被掃到、滑鼠指到時會變
	private static float IconUnits(Location l, float bn)
	{
		float e2 = 1f - (1f - bn) * (1f - bn), zz = 0.35f + 0.65f * e2 + 0.12f * MathF.Sin(MathHelper.Pi * bn);
		return (l == shownHere ? 1.5f : 1.25f) * (1f + FogPopScale(l)) * zz * view.PinScale * (l == map.HighlightedLocation ? 1.2f : 1f);
	}
	private static void IconDrawCore(Sprite s, ISpriteBatch sb, Vector2 pos, Color c, float rot, float scale, SpriteEffects fx, float? depth)
	{
		if (!drawing || view == null || map == null) { s.Draw(sb, pos, c, rot, scale, fx, depth); return; }
		for (int k = iconCursor; k < savedLocations.Count; k++)
		{
			Location l = savedLocations[k].Item1;
			if (l.Type == null || (l.Type.Sprite != s && l.Type.RadiationSprite != s) || Vector2.DistanceSquared(savedScreen[k], pos) > 4f) { continue; }
			iconCursor = k + 1; Vector2 real = D(l);
			iconHidden = null; shortLoc = null;
			if (!Vis(l)) { iconLast = null; iconHidden = l; return; }           // 迷霧還沒開到這個站點：先不畫
			float bn = view.BornAt(real), a = view.EdgeAt(real); iconLast = null;
			if (a * bn <= 0f) { iconHidden = l; return; }
			bool cur = l == shownHere, on = neighbours.Contains(l) && !cur;
			float e2 = 1f - (1f - bn) * (1f - bn), K = view.PinScale;
			bool hot = on || cur, been = l.Visited;
			float pa = FogPopAlpha(l);                                               // 剛被聲納掃到：由大縮到正常大小、淡入
			float units = IconUnits(l, bn), h = view.TopH + (0.1f + 0.9f * (1f - e2)) * SonarView.W * K;
			var (grow, tilt, dye) = NewsPose(l);                                    // 新聞的光撞上圖示：脹大、輕輕歪一下、變成標記的顏色
			Vector2 p = mapRectAt + view.Project(real, h); float px = units * SonarView.W * view.PixelsPerMap(real, view.TopH) * grow;
			Color own = OwnColor(l), tint = !cur && !been ? (on ? Color.White : new Color(220, 230, 227)) : cur && own == PlainColor ? new Color(159, 240, 212) : own;
			float show = MathHelper.Lerp(hot || (been && IsMine(l)) ? 1f : been ? 0.8f : 0.45f, 1f, NewsAmount(l));   // 新聞講到它的時候變成全亮
			float alpha = a * show * bn * pa; if (dye > 0.003f) { tint = Color.Lerp(tint, NewsColor(l), dye); }
			DrawNewsBeam(sb, l, real, a * bn * pa * show); rot += tilt;
			s.Draw(sb, p, tint * alpha, rot, px / Math.Max(1f, Math.Max(s.size.X, s.size.Y)), fx, depth);
			iconLast = l; iconLastPx = px; iconLastPos = p; iconLastRot = rot; shortLoc = l; shortPx = px; shortPos = p; shortBase = iconLastBase = px / ((cur ? 1.2f : 1f) * (l == map.HighlightedLocation ? 1.2f : 1f)); iconLastA = shortA = a * bn * pa;   /* 派系小圖示照原版不淡化（12-21）；以前是能去 1、去過 0.7、沒去過 0.4 */
			return;
		}
		if (iconLast?.Faction?.Prefab is FactionPrefab fp && s == (fp.IconSmall ?? fp.Icon))      // 派系標誌：圖示左下（網頁 em）
		{
			// 地圖拉遠（桌上比例 0.5 → 0.25）時慢慢縮成七成、收一點亮度，整張戰役才不會全是派系標誌；平常視角不變（網頁 em 同樣算法）。
			// 所在站、現在能去的站、新聞正在講的站不變暗
			// 上色的地方很少的圖（聯盟的星星）：背後有暗影、拉遠時只縮成九成；變暗跟別的派系一樣，沒去過的站是半透明（12-23）
			bool slim = factionIcons.TryGetValue(s, out FactionIcon fi) && fi != null && fi.Slim;
			float far = Smooth((0.5f - view.Zoom) / 0.25f), small = MathHelper.Lerp(1f, slim ? 0.9f : 0.7f, far), near = slim ? 1f : MathHelper.Lerp(1f, 0.85f, far);
			float seenA = iconLast == shownHere || neighbours.Contains(iconLast) ? 1f : MathHelper.Lerp(1f, iconLast.Visited ? 0.85f : 0.6f, far);
			float mark = iconLastA * MathHelper.Lerp(seenA, 1f, NewsAmount(iconLast));
			// 黑邊削細、圖案跟傳送門一樣大、位置跟傳送門左右對稱（網頁 em）；顏色用派系自己的（原版新聞時會閃黃，我們不閃）
			if (fi != null && !fi.Tex.IsDisposed)
			{
				float box = iconLastBase * 0.84f; Vector2 off = new Vector2(-0.517f, 0.458f) * box * near; float cs = MathF.Cos(iconLastRot), sn = MathF.Sin(iconLastRot);
				sb.Draw(fi.Tex, iconLastPos + new Vector2(off.X * cs - off.Y * sn, off.X * sn + off.Y * cs), null, fp.IconColor * mark, iconLastRot, fi.Origin, new Vector2(box * small * GateSeen / fi.Size), fx, 0f);
				iconLast = null; return;
			}
			float em = iconLastPx * 0.7f;   // 圖還沒處理好或處理不了：官方原圖，站點圖示的 0.7 倍
			s.Draw(sb, iconLastPos + new Vector2(-0.62f, 0.55f) * em * near, c * mark, rot, em * small / Math.Max(1f, Math.Max(s.size.X, s.size.Y)), fx, depth);
			iconLast = null; return;
		}
		if (iconHidden?.Faction?.Prefab is FactionPrefab hp && s == (hp.IconSmall ?? hp.Icon)) { iconHidden = null; return; }   // 站點圖示沒畫（桌面外、迷霧裡）：派系標誌也不畫，不會單獨留在桌子外面
		s.Draw(sb, pos, c, rot, scale, fx, depth);
	}

	// 桌面外、迷霧還沒掃到、開機還沒長到的站點：讓官方當成「不在畫面裡」，整個站點都跳過
	// （站點圖示、派系標誌、DLC 掛在每個站點上的圖示例如捷徑，都不會留在圓桌外面），照網頁
	internal static bool StationRect(ref Rectangle rect, Rectangle src)
	{
		if (!rect.Intersects(src)) { return false; }
		try
		{
			if (!drawing || view == null || map == null) { return true; }
			float cx = src.X + src.Width / 2, cy = src.Y + src.Width / 2;      // 官方：X＝(int)站點畫面位置 − 寬/2，Y 也是用寬
			for (int k = rectCursor; k < savedLocations.Count && k < savedScreen.Count; k++)
			{
				Vector2 at = savedScreen[k]; if (MathF.Abs(at.X - cx) > 2.5f || MathF.Abs(at.Y - cy) > 2.5f) { continue; }
				rectCursor = k + 1; Location l = savedLocations[k].Item1; Vector2 real = D(l);
				return Vis(l) && view.EdgeAt(real) * view.BornAt(real) > 0f;
			}
		}
		catch { }
		return true;
	}
	private static readonly MethodInfo rectIntersects = AccessTools.Method(typeof(Rectangle), "Intersects", new[] { typeof(Rectangle) });
	private static IEnumerable<CodeInstruction> RectTranspiler(IEnumerable<CodeInstruction> ins)
	{
		MethodInfo t = AccessTools.Method(typeof(BaSonarMap), nameof(StationRect)); int n = 0;
		foreach (CodeInstruction c in ins)
		{
			if (rectIntersects != null && (c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Call) && c.operand is MethodInfo mi && mi == rectIntersects) { c.opcode = OpCodes.Call; c.operand = t; n++; }
			yield return c;
		}
		if (n != 1) { throw new InvalidOperationException("官方判斷站點在不在畫面裡的寫法變了（" + n + "）"); }
	}
	private static bool OffScreenPrefix() => !drawing;                     // 官方貼在螢幕左右兩邊的「畫面外任務／站點」圖示：不畫；衝著玩家來的潛艇和玩家哨站改用桌緣的同色箭頭（DrawMarks 最後）
	// DLC（Home & Harbor）的捷徑小門圖示：原本貼在「站點＋(20,20)×原版縮放」、大小也乘原版縮放；改成貼在我們站點圖示的右下角、大小跟著站點圖示（派系標誌在左下）。
	// 只改它拿到的位置和縮放，滑鼠提示和點擊照它自己的算法走。
	private static Harmony marksHarmony; private static int shortcutTries; private static bool shortcutDone; private static double shortcutAt = -99;
	private static void EnsureShortcutPatch()
	{
		if (shortcutDone || marksHarmony == null || shortcutTries >= 5 || Timing.TotalTime - shortcutAt < 2.0) { return; }   // 找 DLC 的類別要掃過所有組件，不便宜：兩秒試一次、最多五次，沒裝 DLC 就不再找
		shortcutAt = Timing.TotalTime;
		shortcutTries++;
		try
		{
			Type st = AccessTools.TypeByName("HomeAndHarbor.LocationShortcutManager"); if (st == null) { return; }   // 沒裝 DLC：之後再試幾次就不試了
			shortcutDone = true; HarmonyMethod P(string n) => new HarmonyMethod(AccessTools.Method(typeof(BaSonarMap), n));
			MethodInfo mn = AccessTools.Method(st, "DrawLocationName"); if (mn != null) { marksHarmony.Patch(mn, P(nameof(ShortcutNamePrefix))); }   // 要比呼叫它的 OnDrawMapLocation 先掛，不然可能已經被併進去
			MethodInfo mi = AccessTools.Method(st, "OnDrawMapLocation"); if (mi != null) { marksHarmony.Patch(mi, P(nameof(ShortcutPrefix))); try { marksHarmony.Patch(mi, transpiler: P(nameof(GateIconTranspiler))); } catch (Exception e) { Ba.MainMenu.BaLog.LogError("DLC 傳送門圖示改不了深淺（照 DLC 原本的亮度畫）：" + e.Message); } }
			scTarget = AccessTools.Field(st, "highlightedShortcutLocation"); scPanel = AccessTools.Field(st, "locationShortcutsPanel");
			MethodInfo ma = AccessTools.Method(st, "OnAfterDrawMap"); if (ma != null && scTarget != null && scPanel != null) { marksHarmony.Patch(ma, P(nameof(ShortcutAfterPrefix))); }
		}
		catch (Exception e) { shortcutDone = true; Ba.MainMenu.BaLog.LogError("DLC 捷徑圖示掛不上（照 DLC 原本的位置畫）：" + e.Message); }
	}
	// 傳送門圖示的深淺照網頁：所在站、現在能去的站全亮，去過的七成，沒去過的四成（DLC 一律全亮，整張戰役時每站一個亮菱形）。滑鼠指到就全亮。只改畫出來的透明度，能不能點、能去哪裡都是 DLC 自己的
	private static float GateLit(Location l, bool pointed) => pointed || l == null || l == shownHere || neighbours.Contains(l) ? 1f : l.Visited ? 0.7f : 0.4f;
	internal static void GateIconDraw(Sprite s, ISpriteBatch sb, Vector2 pos, Color c, float rot, float scale, SpriteEffects fx, float? depth)
	{
		try { if (drawing && view != null && shortLoc != null) { c *= GateLit(shortLoc, Vector2.Distance(PlayerInput.MousePosition, pos) < Math.Max(s.size.X, s.size.Y) * 0.5f * scale) * shortA; } } catch { }
		s.Draw(sb, pos, c, rot, scale, fx, depth);
	}
	private static IEnumerable<CodeInstruction> GateIconTranspiler(IEnumerable<CodeInstruction> ins) => Redirect(ins, nameof(GateIconDraw));
	// DLC 傳送門選單正指著的目的地（選單沒開就是 null）
	private static readonly Color TargetColor = new Color(173, 216, 230);           // DLC 用的淡藍（LightBlue）
	private static FieldInfo scTarget, scPanel;
	private static Location ShortcutTarget() { try { return scPanel?.GetValue(null) is GUIComponent p && p.Visible ? scTarget?.GetValue(null) as Location : null; } catch { return null; } }
	// DLC 在整張地圖畫完之後，把目的地框成原版的六角框（大小照原版縮放，跟我們的圖示對不上）：換成跟選取目的地同一套的雙層框，顏色用 DLC 的淡藍；不在桌面上時由桌緣名牌表示（DrawRim）
	private static bool ShortcutAfterPrefix(SpriteBatch spriteBatch)
	{
		if (!drawing || view == null || map == null) { return true; }
		Location l = ShortcutTarget(); if (l == null) { return true; }
		try
		{
			Vector2 real = D(l); float bn = view.BornAt(real), a = view.EdgeAt(real) * bn; if (a <= 0.01f) { return false; }
			double now = Timing.TotalTime; if (l != gateFor || now - gateSeen > 0.25) { gateFor = l; gateT0 = now; } gateSeen = now;   // 換了目的地：演出從頭開始
			float K = view.PinScale, px = (l == shownHere ? 1.5f : 1.25f) * K * SonarView.W * view.PixelsPerMap(real, view.TopH);
			DrawFrame(spriteBatch, mapRectAt + view.Project(real, view.TopH + 0.1f * SonarView.W * K), px, TargetColor * a, gateT0);
			return false;
		}
		catch { return true; }
	}
	// 官方每畫一個站點，會通知所有外掛「這個站在這裡、這麼大」（DLC 的傳送門、別的模組都走這條）。傳出去的一律改成我們桌上這個站點圖示的位置和大小，
	// 外掛畫在站點旁邊的東西就會自動跟著站點、大小也成比例，不用一個一個適配。圖示沒畫出來的站點（桌面外、迷霧裡）不通知，免得單獨留一塊在桌子外面
	internal static void LocationHook(PluginCampaignMapDrawLocationDelegate hook, Location location, CampaignMode campaign, Map m, GUICustomComponent container, SpriteBatch sb, Vector2 pos, float zoom, MapGenerationParams gp)
	{
		if (drawing && view != null && m == map && gp != null)
		{
			if (shortLoc != location || shortPx <= 0f) { return; }
			pos = shortPos; zoom = shortBase / Math.Max(1f, gp.LocationIconSize);
		}
		hook(location, campaign, m, container, sb, pos, zoom, gp);
	}
	private static IEnumerable<CodeInstruction> HookTranspiler(IEnumerable<CodeInstruction> ins)
	{
		MethodInfo t = AccessTools.Method(typeof(BaSonarMap), nameof(LocationHook)); int n = 0;
		foreach (CodeInstruction c in ins)
		{
			if ((c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Call) && c.operand is MethodInfo mi && mi.Name == "Invoke" && mi.DeclaringType == typeof(PluginCampaignMapDrawLocationDelegate)) { c.opcode = OpCodes.Call; c.operand = t; n++; }
			yield return c;
		}
		if (n != 1) { throw new InvalidOperationException("官方通知外掛畫站點的寫法變了（" + n + "）"); }
	}
	private static bool ShortcutPrefix(Location location, ref Vector2 mapIconPosition, ref float zoom)
	{
		try
		{
			if (!drawing || view == null || map == null) { return true; }
			if (shortLoc != location) { return false; }                      // 這個站點的圖示沒畫出來（桌面外、迷霧裡）：小門也不畫
			float em = shortBase * 0.84f, z = em / 42f; if (z <= 0f) { return false; }   // 照原版：站點圖示的 0.84 倍（12-21；以前約 0.58 倍，顯得派系圖示特別大）。   // 42＝小門圖示 48 像素 × DLC 的 0.875
			Vector2 want = shortPos + new Vector2(0.517f, 0.458f) * em;   /* 離站點的距離跟派系小圖示對稱（圖變大了，倍數跟著調） */ zoom = z; mapIconPosition = want - new Vector2(20f, 20f) * z;
		}
		catch { }
		return true;
	}

	// 航線上的官方圖示（信標站、獵場、封鎖、耐壓、任務潛艇）：照透視縮放、桌緣外淡出
	internal static void MarkDraw(Sprite s, ISpriteBatch sb, Vector2 pos, Color c, float rot, float scale, SpriteEffects fx, float? depth)
	{
		try { MarkDrawCore(s, sb, pos, c, rot, scale, fx, depth); }
		catch (Exception e) { if (!markErrLogged) { markErrLogged = true; Ba.MainMenu.BaLog.LogError("大地圖圖示出錯（照原版畫這個圖示）：" + e); } s.Draw(sb, pos, c, rot, scale, fx, depth); }   // 出錯不讓遊戲當機：只記一次，這個圖示照原版畫
	}
	private static void MarkDrawCore(Sprite s, ISpriteBatch sb, Vector2 pos, Color c, float rot, float scale, SpriteEffects fx, float? depth)
	{
		if (!drawing || view == null || map == null || map.zoom <= 0f) { s.Draw(sb, pos, c, rot, scale, fx, depth); return; }
		if (movingIcons.Contains(s)) { return; }   // 移動中的派系潛艇只畫全息模型
		if (curConn != null && !RouteShown(map, curConn)) { return; }   // 沒畫出來的航線，上面的圖示也不畫
		float grow = 0.92f * SonarView.W / 28f, fit = rot == 0f ? s.size.X / Math.Max(1f, Math.Max(s.size.X, s.size.Y)) : 1f;   // 照網頁：最長邊 .92 單位（耐壓 1.05）。官方是「寬度」28（耐壓 32），所以瘦高的圖要再乘 fit，不然獵場、鎖會比網頁大四五成（12-23）。任務圖示（會轉向）不是照寬度算的，不乘
		if (curConn != null)                                                  // 圖示貼回彎曲航線：照在官方直線上的比例，換到彎曲航線上同比例的位置（保留旁邊的偏移）
		{
			Vector2[] path = PathOf(curConn); Vector2 s0 = mapRectAt + view.Project(path[0], view.TopH), s1 = mapRectAt + view.Project(path[^1], view.TopH), ab = s1 - s0; float ll = ab.LengthSquared();
			if (ll > 1f)
			{
				float f = MathHelper.Clamp(Vector2.Dot(pos - s0, ab) / ll, 0f, 1f); Vector2 off = pos - (s0 + ab * f);
				int n = Math.Max(1, curConn.IconCount); float zs = Math.Max(0.5f, view.Zoom), dl = Vector2.Distance(path[0], path[^1]) / SonarView.W * view.Zoom;   // 航線兩頭在桌上的距離（網頁單位）
				if (n > 1) { grow *= MathHelper.Clamp((dl - 1.5f * zs) / (n * 0.92f * zs), 0.6f, 1f); }   // 排不下就連間距一起縮，最多縮到六成
				f = MathHelper.Clamp(0.5f + (f - 0.5f) * grow, 0f, 1f);                                  // 圖示變大，彼此的間距也跟著拉開
				pos = mapRectAt + view.Project(SonarView.PathAt(path, f), view.TopH) + off * grow;
			}
		}
		Vector2 real = view.Unproject(pos - mapRectAt, view.TopH);
		if (curConn != null && travels.Count > 0)                              // 讓道（照網頁）：陣營潛艇靠近時，圖示往航線側邊移開到剛好不重疊，離開就回到航線上；看不到的潛艇不推，免得洩漏位置
		{
			float zs2 = Math.Max(0.5f, view.Zoom), unit = SonarView.W / Math.Max(0.05f, view.Zoom), wv = 0f;   // unit＝網頁 1 單位在桌面座標是多少
			foreach (TravelItem t in travels)
			{
				if (t.Vis < 0.05f) { continue; }
				float d = Vector2.Distance(real, t.Pos) / unit, r0 = 1.0f * zs2, r1 = 1.6f * zs2;
				if (d < r1) { float q = Math.Min(1f, (r1 - d) / (r1 - r0)); wv = Math.Max(wv, q * q * (3f - 2f * q)); }
			}
			if (wv > 0f)
			{
				Vector2[] route = PathOf(curConn); Vector2 dir = route[^1] - route[0];
				if (dir.LengthSquared() > 1e-6f) { dir.Normalize(); real += new Vector2(-dir.Y, dir.X) * ((0.46f * (grow * 28f / (0.92f * SonarView.W)) + 0.28f) * zs2 * wv * unit); pos = mapRectAt + view.Project(real, view.TopH); }
			}
		}
		float v = view.EdgeAt(real) * view.BornAt(real); if (v <= 0f) { return; }
		float k = view.PixelsPerMap(real, view.TopH) * view.PinScale / map.zoom;
		float far = MathHelper.Clamp(view.Zoom / 0.5f, 0.9f, 1f);              // 看整張戰役（比滾輪最遠的 0.5 還遠）時，航線上的圖示再縮小，最多到九成；正常縮放不變（照網頁 far）
		s.Draw(sb, pos, c * v, rot, scale * k * grow * fit * far, fx, depth);
	}

	private static readonly MethodInfo spriteDraw = AccessTools.Method(typeof(Sprite), "Draw", new[] { typeof(ISpriteBatch), typeof(Vector2), typeof(Color), typeof(float), typeof(float), typeof(SpriteEffects), typeof(float?) });
	private static IEnumerable<CodeInstruction> Redirect(IEnumerable<CodeInstruction> ins, string to)
	{
		MethodInfo t = AccessTools.Method(typeof(BaSonarMap), to); int n = 0;
		foreach (CodeInstruction c in ins)
		{
			if ((c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Call) && c.operand is MethodInfo mi && mi == spriteDraw) { c.opcode = OpCodes.Call; c.operand = t; n++; }
			yield return c;
		}
		if (n == 0) { throw new InvalidOperationException("官方大地圖圖示的寫法變了"); }
	}
	private static IEnumerable<CodeInstruction> IconTranspiler(IEnumerable<CodeInstruction> ins) => Redirect(ins, nameof(IconDraw));
	// 目前位置／選取的六角框（原版用 Vector2 縮放那個 Draw）：跟著站點圖示一起在桌緣外淡出，不會圖示消失框還在
	private static readonly MethodInfo spriteDrawV = AccessTools.Method(typeof(Sprite), "Draw", new[] { typeof(ISpriteBatch), typeof(Vector2), typeof(Color), typeof(Vector2), typeof(float), typeof(Vector2), typeof(SpriteEffects), typeof(float?) });
	private static IEnumerable<CodeInstruction> IndicatorTranspiler(IEnumerable<CodeInstruction> ins)
	{
		MethodInfo t = AccessTools.Method(typeof(BaSonarMap), nameof(IndicatorDraw));
		foreach (CodeInstruction c in ins) { if (spriteDrawV != null && (c.opcode == OpCodes.Callvirt || c.opcode == OpCodes.Call) && c.operand is MethodInfo mi && mi == spriteDrawV) { c.opcode = OpCodes.Call; c.operand = t; } yield return c; }
	}
	private static FieldInfo genParams;
	internal static void IndicatorDraw(Sprite s, ISpriteBatch sb, Vector2 pos, Color c, Vector2 origin, float rot, Vector2 scale, SpriteEffects fx, float? depth)
	{
		try
		{
			if (drawing && view != null && map != null)
			{
				genParams ??= AccessTools.Field(typeof(Map), "generationParams");
				var gp = genParams?.GetValue(map) as MapGenerationParams;
				Location l = gp != null && s == gp.CurrentLocationIndicator ? shownHere : gp != null && s == gp.SelectedLocationIndicator ? (map.SelectedLocation ?? map.HighlightedLocation) : null;
				if (l != null)
				{
					Vector2 real = D(l); float a = view.EdgeAt(real) * view.BornAt(real); if (a <= 0.01f) { return; } c *= a;
					float K = view.PinScale, px = (l == shownHere ? 1.5f : 1.25f) * K * SonarView.W * view.PixelsPerMap(real, view.TopH);   // 這個站點圖示在畫面上的大小
					bool sel = s == gp.SelectedLocationIndicator;
					if (sel)
					{
						// 選取目的地的框（12-21 改版，照網頁第 7 款）：不畫原版的六角框圖，改畫我們自己的內圈細線六角＋外圈三段。
						// 位置跟站點圖示同一個中心（含開機時從上方落下的高度）；大小是原本的九成；內外兩圈各自微微呼吸，外圈慢一點點、錯開
						float bn = view.BornAt(real), e2 = 1f - (1f - bn) * (1f - bn);
						Vector2 at = mapRectAt + view.Project(real, view.TopH + (0.1f + 0.9f * (1f - e2)) * SonarView.W * K);
						// 這裡只記下位置，等所有站點圖示都畫完再畫（DrawSelect），框才會在圖示上面、不被擋住（12-21）
						double nowT = Timing.TotalTime; if (l != selFor || nowT - selSeen > 0.25) { selFor = l; selT0 = nowT; }   // 換了目的地、或剛選取：演出從頭開始
						selSeen = nowT; selOn = true; selAtPos = at; selPx = px; selA = c.A / 255f;
						return;
					}
					scale = Vector2.One * (px * 0.8f / Math.Max(1f, s.size.X));
					pos = mapRectAt + view.Project(real, view.TopH + 0.1f * SonarView.W * K);
				}
			}
		}
		catch { }
		s.Draw(sb, pos, c, origin, rot, scale, fx, depth);
	}
	// 選取框的兩張小圖（白色、已乘透明度；畫的時候染官方的指示色）：用算的，不另外帶圖。線＝細實線＋一圈很淡的柔光（照網頁的畫法）
	private const int SelSize = 256;
	private static bool selOn; private static Vector2 selAtPos; private static float selPx, selA; private static Location selFor; private static double selT0 = -9, selSeen = -9;
	// 選取框本體：站點圖示畫完之後才畫（在圖示上面、字牌下面）
	private static void DrawSelect(SpriteBatch sb)
	{
		if (!selOn || view == null) { return; }
		selOn = false; DrawFrame(sb, selAtPos, selPx, new Color(168, 238, 214) * selA, selT0);   // 比官方的指示色亮一點
	}
	// 雙層框：內圈細線六角＋外圈三段。選取目的地（淡綠）和傳送門選單指著的目的地（淡藍）共用
	private static void DrawFrame(SpriteBatch sb, Vector2 pos, float px, Color col, double t0)
	{
		// 大小＝站點圖示的 1.94 倍；鏡頭拉遠（桌上的地圖比平常的 0.77 還小）時再放大一點，最多兩成
		float far = 1f + 0.2f * MathHelper.Clamp((0.77f - view.Zoom) / 0.385f, 0f, 1f), full = px * 1.94f * far;
		// 線的粗細照畫面上的像素定（內圈約 1.76、外圈約 2.4，跟著介面比例），地圖縮小時不會細到看不見：粗細有變才重算小圖，算過的留著重用
		int key = Math.Clamp((int)MathF.Round(1.6f * GUI.Scale * SelSize / Math.Max(20f, full) * 2f), 3, 26);
		var (texIn, texBar) = MakeSelect(sb.GraphicsDevice, key);
		float e = (float)(Timing.TotalTime - t0), tt = (float)Timing.TotalTime * 2.6f, bi = MathF.Sin(tt), bo = MathF.Sin(tt - 1.1f), z = full / SelSize;
		// 選取的當下：內圈先從 1.9 倍瞬間縮到定位（0.18 秒），接著外面三條一條一條就位（各晚 0.06 秒）；之後內外圈各自微微呼吸、錯開
		static (float, float) In(float x) => x <= 0f ? (1.9f, 0f) : (1f + 0.9f * MathF.Pow(1f - Math.Min(1f, x), 3f), Math.Min(1f, x * 3f));
		var half = new Vector2(SelSize * 0.5f);
		var (s0, a0) = In(e / 0.18f);
		sb.Draw(texIn, pos, null, col * ((0.9f + 0.1f * bi) * a0), 0f, half, new Vector2(z * (1f + 0.02f * bi) * s0), SpriteEffects.None, 0f);
		for (int k = 0; k < 3; k++)
		{
			var (s1, a1) = In((e - 0.14f - 0.06f * k) / 0.18f); if (a1 <= 0f) { continue; }
			sb.Draw(texBar, pos, null, col * ((0.88f + 0.12f * bo) * a1), k * MathHelper.TwoPi / 3f, half, new Vector2(z * (1f + 0.035f * bo) * s1), SpriteEffects.None, 0f);   // 同一條轉 120 度畫三次
		}
	}
	private static readonly Dictionary<int, (Texture2D, Texture2D)> selTex = new Dictionary<int, (Texture2D, Texture2D)>();   // 線寬（小圖裡的半像素數）→ 內圈、外圈
	internal static void DisposeSelect() { foreach (var (a, b) in selTex.Values) { a?.Dispose(); b?.Dispose(); } selTex.Clear(); }
	private static (Texture2D, Texture2D) MakeSelect(GraphicsDevice device, int key)
	{
		if (selTex.TryGetValue(key, out var had) && had.Item1 != null && !had.Item1.IsDisposed && had.Item2 != null && !had.Item2.IsDisposed) { return had; }
		float w = key * 0.5f;   // 內圈的線寬（小圖的像素）；外圈是 1.5 倍
		Vector2 Hx(float r, int i) { float a = -MathHelper.PiOver2 + i * MathHelper.Pi / 3f; return new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r); }   // 尖端朝上的六角形頂點
		float Seg(Vector2 p, Vector2 a, Vector2 b) { Vector2 ab = b - a; float t = MathHelper.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0f, 1f); return Vector2.Distance(p, a + ab * t); }
		Texture2D Make(List<(Vector2, Vector2)> segs, float halfWidth)
		{
			var d = new Color[SelSize * SelSize];
			for (int y = 0; y < SelSize; y++)
			{
				for (int x = 0; x < SelSize; x++)
				{
					var p = new Vector2(x + 0.5f - SelSize * 0.5f, y + 0.5f - SelSize * 0.5f); float m = 999f;
					foreach (var (a, b) in segs) { m = Math.Min(m, Seg(p, a, b)); }
					float al = MathHelper.Clamp(halfWidth + 0.5f - m, 0f, 1f) + 0.15f * MathF.Exp(-m * m / 66f);   // 實線＋柔光（網頁是模糊半徑 23／512）
					d[y * SelSize + x] = Color.White * MathHelper.Clamp(al, 0f, 1f);
				}
			}
			var t = new Texture2D(device, SelSize, SelSize); t.SetData(d); return t;
		}
		var inner = new List<(Vector2, Vector2)>(); for (int i = 0; i < 6; i++) { inner.Add((Hx(80f, i), Hx(80f, i + 1))); }
		var outer = new List<(Vector2, Vector2)>(); { Vector2 a = Hx(102f, 0), b = Hx(102f, 1); outer.Add((Vector2.Lerp(a, b, 0.2f), Vector2.Lerp(b, a, 0.2f))); }   // 外圈只做一條，畫的時候轉 120 度畫三次（三條才能一條一條就位）
		var made = (Make(inner, w * 0.5f * 1.21f), Make(outer, w * 0.75f)); selTex[key] = made; return made;   // 內圈加粗兩次，各一成（12-21）
	}
	private static IEnumerable<CodeInstruction> MarkTranspiler(IEnumerable<CodeInstruction> ins) => Redirect(ins, nameof(MarkDraw));
	private static bool BubblePrefix() => !drawing;
	private static LocationConnection curConn;
	private static void ConnPrefix(LocationConnection connection) { curConn = drawing ? connection : null; }   // 正在畫哪一條航線（圖示貼回彎曲航線用）                                     // 官方的任務／事件泡泡改由字牌表示

	private static void AttachMarks(Harmony h)
	{
		Type t = typeof(BaSonarMap); HarmonyMethod M(string n) => new HarmonyMethod(AccessTools.Method(t, n)); marksHarmony = h;
		h.Patch(AccessTools.Method(typeof(Map), "Draw"), transpiler: M(nameof(IconTranspiler)));
		try { h.Patch(AccessTools.Method(typeof(Map), "Draw"), transpiler: M(nameof(IndicatorTranspiler))); } catch (Exception e) { Ba.MainMenu.BaLog.LogError("六角框淡出掛不上（照原版畫）：" + e.Message); }
		h.Patch(AccessTools.Method(typeof(Map), "DrawConnection"), prefix: M(nameof(ConnPrefix)), transpiler: M(nameof(MarkTranspiler)));
		MethodInfo local = AccessTools.FirstMethod(typeof(Map), x => x.Name.Contains("DrawConnection") && x.Name.Contains("DrawIcon"));
		if (local != null) { h.Patch(local, transpiler: M(nameof(MarkTranspiler))); }
		h.Patch(AccessTools.Method(typeof(Map), "DrawNotificationIcons"), M(nameof(BubblePrefix)));
		try { h.Patch(AccessTools.Method(typeof(Map), "Draw"), transpiler: M(nameof(HookTranspiler))); } catch (Exception e) { Ba.MainMenu.BaLog.LogError("外掛畫在站點旁的東西沒有跟著站點（照原版的大小畫）：" + e.Message); }
		try { h.Patch(AccessTools.Method(typeof(Map), "Draw"), transpiler: M(nameof(RectTranspiler))); } catch (Exception e) { Ba.MainMenu.BaLog.LogError("桌面外的站點掛不上（桌外可能留有圖示）：" + e.Message); }
		try { h.Patch(AccessTools.Method(typeof(Map), "DrawOffScreenMissionIcon"), M(nameof(OffScreenPrefix))); } catch (Exception e) { Ba.MainMenu.BaLog.LogError("畫面外箭頭掛不上（照原版畫）：" + e.Message); }
	}

	// ───── 字牌與滑鼠航線（畫在底部介面下面） ─────
	private static Texture2D plate, tri; private static GUIFont labelFont;
	private static readonly Dictionary<string, (string text, float width)> labelText = new Dictionary<string, (string, float)>();
	private static string labelLang;

	private static void EnsureLabelTextures(GraphicsDevice d)
	{
		if (plate != null && !plate.IsDisposed) { return; }
		var a = new Color[32 * 32];                                          // 邊緣柔化的暗底（網頁 blur 10px）
		for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
		{
			float dx = Math.Max(0f, Math.Abs(x + 0.5f - 16f) - 6f) / 10f, dy = Math.Max(0f, Math.Abs(y + 0.5f - 16f) - 6f) / 10f, r = MathF.Sqrt(dx * dx + dy * dy), k = MathHelper.Clamp(1f - r, 0f, 1f); k = k * k * (3f - 2f * k);
			a[y * 32 + x] = Color.White * k;
		}
		plate = new Texture2D(d, 32, 32); plate.SetData(a);
		var b = new Color[32 * 32];                                          // 往右的小三角形
		for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
		{
			float px = x + 0.5f, py = y + 0.5f, edge = Math.Min(px - 2f, Math.Min((30f - px) * 16f / 28f - Math.Abs(py - 16f), 30f));
			b[y * 32 + x] = Color.White * MathHelper.Clamp(edge + 0.5f, 0f, 1f);
		}
		tri = new Texture2D(d, 32, 32); tri.SetData(b);
	}

	private static string CheckLabelLanguage() { string lang = GameSettings.CurrentConfig.Language.Value.ToString().ToLowerInvariant(); if (lang != labelLang) { labelLang = lang; labelText.Clear(); } return lang; }
	private static (string text, float width) LabelText(Mark mk)
	{
		string lang = CheckLabelLanguage();
		if (labelText.TryGetValue(mk.Code, out var r)) { return r; }
		bool tc = lang.Contains("traditional"), sc = lang.Contains("simplified"), ru = lang.Contains("russian");   // 俄文用語照遊戲官方俄文版（任務＝Миссия）
		string w = mk.Kind == 2 ? (tc ? "任務" : sc ? "任务" : ru ? "Миссия" : "Mission") : mk.Kind == 3 ? (tc || sc ? "事件" : ru ? "Событие" : "Event") : (tc ? "遭襲" : sc ? "遇袭" : ru ? "Нападение" : "Attacked");
		labelFont ??= GUIStyle.SubHeadingFont; string t = BaLeaveButton.Caps(labelFont, w + " [" + mk.Code + "]");   // 先轉成畫出來的大小寫再量寬度（英文會自動變大寫，字會超出底牌）
		r = (t, labelFont.MeasureString(t).X / Math.Max(1f, labelFont.Size)); labelText[mk.Code] = r; return r;
	}

	private static void Plate(SpriteBatch sb, float x, float y, float w, float h, float soft, Color c)
	{
		int s = (int)Math.Max(2f, soft * 2f);
		sb.Draw(plate, new Rectangle((int)x, (int)y, s, (int)h), new Rectangle(0, 0, 16, 32), c);
		sb.Draw(plate, new Rectangle((int)x + s, (int)y, Math.Max(1, (int)(w - 2 * s)), (int)h), new Rectangle(15, 0, 2, 32), c);
		sb.Draw(plate, new Rectangle((int)(x + w) - s, (int)y, s, (int)h), new Rectangle(16, 0, 16, 32), c);
	}

	private static void Branch(SpriteBatch sb, Vector2 a, Vector2 b, Vector2 c, float r, Color col, float o)
	{
		Vector2 d = b - a; float l = d.Length(); Vector2 a2 = l > 1e-3f ? a + d / l * r : a;
		foreach (var (k, al) in new[] { (4f, 0.10f), (2.2f, 0.16f), (1f, 0.9f) })
		{
			Color cc = col * (al * o); float w = k * 1.1f;
			GUI.DrawLine(sb, a2, b, cc, 0f, w); GUI.DrawLine(sb, b, c, cc, 0f, w);
			for (int i = 0; i < 14 && r > 0f; i++) { float t0 = i * MathHelper.TwoPi / 14f, t1 = (i + 1) * MathHelper.TwoPi / 14f; GUI.DrawLine(sb, a + new Vector2(MathF.Cos(t0), MathF.Sin(t0)) * r, a + new Vector2(MathF.Cos(t1), MathF.Sin(t1)) * r, cc, 0f, w); }
		}
	}

	// 一張字牌：照網頁 512x128 的排法，k＝每個畫布像素是幾個畫面像素；B＝枝條轉角（底牌左下的底線起點）
	private static void LabelCard(SpriteBatch sb, Vector2 B, float k, string text, float textUnits, Color col, float o)
	{
		float pw = Math.Min(504f, textUnits * 54f + 66f); Vector2 O = B - new Vector2(4f, 106f) * k;
		Plate(sb, O.X + 4f * k, O.Y + 22f * k, (pw - 0f) * k, 86f * k, 10f * k, new Color(2, 12, 16) * (0.85f * o));
		float cy = O.Y + 66f * k; sb.Draw(tri, new Rectangle((int)(O.X + 20f * k), (int)(cy - 13f * k), (int)Math.Max(2f, 22f * k), (int)Math.Max(2f, 26f * k)), col * o);
		float sc = 54f * k / Math.Max(1f, labelFont.Size); Vector2 sz = labelFont.MeasureString(text) * sc;
		labelFont.DrawString(sb, text, new Vector2(O.X + 54f * k, cy - sz.Y * 0.5f), col * o, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
	}

	private static readonly List<Vector2> dashPts = new List<Vector2>();
	private static readonly List<float> dashVis = new List<float>();     // 每一點畫不畫（0～1）：一進迷霧或出圓桌，後面整條不畫
	// 潛艇路徑線取代航線（12-21，照網頁）：路徑線經過的那一段，底下的靜態航線不畫（不會兩條虛線疊在一起）。
	// 這裡記下路徑線看得到的點和它走的航線；下一格畫立體層之前交給 SonarView（Collect），那幾段的靜態虛線就跳過
	private static readonly HashSet<Vector2[]> coverPaths = new HashSet<Vector2[]>(); private static readonly List<Vector2> coverPts = new List<Vector2>();
	private static Vector2[] PathBetween(Location a, Location b)
	{
		foreach (LocationConnection c in a.Connections) { if ((c.Locations[0] == a ? c.Locations[1] : c.Locations[0]) == b) { return PathOf(c); } }
		return null;
	}
	private static readonly List<bool> dashGap = new List<bool>();       // 這一點跟前一點之間不連：中間是站點圖示
	private static void DashLeg(List<Vector2> pts, Vector2 rectAt, Location a, Location b, float from, float h)   // a 往 b 的一段：兩頭停在圖示外緣；from ≥ 0＝從半路開始（潛艇現在的位置）
	{
		Vector2[] route = PathBetween(a, b); float t0 = from, t1 = 1f;
		if (route != null) { bool rev = Vector2.DistanceSquared(route[0], D(a)) > Vector2.DistanceSquared(route[^1], D(a)); if (from < 0f) { t0 = RouteCut(a, route, rev); } t1 = 1f - RouteCut(b, route, !rev); }
		t0 = Math.Max(0f, t0); t1 = Math.Max(t0, t1);
		for (int j = from < 0f ? 0 : 1; j <= 24; j++) { DashAdd(pts, rectAt, Along(a, b, t0 + (t1 - t0) * j / 24f), h, route); dashGap.Add(j == 0); }   // 每段取 24 點（照網頁），貼著航線原本的位置
	}
	private static void DashAdd(List<Vector2> pts, Vector2 rectAt, Vector2 table, float h, Vector2[] route = null)
	{
		pts.Add(rectAt + view.Project(table, h)); float v = FogVisAt(table) * view.EdgeAt(table), vv = dashVis.Count > 0 ? Math.Min(v, dashVis[dashVis.Count - 1]) : 1f; dashVis.Add(vv);
		if (route != null && vv > 0.5f) { coverPaths.Add(route); coverPts.Add(table); }
	}
	// 流動的虛線（網頁 setLineDash 7,6、每秒往前 24 像素），三層：外光、柔光、芯
	private static void Dashed(SpriteBatch sb, List<Vector2> pts, Color col, float o, float ui)
	{
		float dash = 7f * ui, gap = 6f * ui, period = dash + gap, off = (float)(Timing.TotalTime * 24.0 * ui % period);
		foreach (var (k, al) in new[] { (5f, 0.10f), (2.4f, 0.18f), (1.3f, 0.9f) })
		{
			Color c = col * (al * o); float run = off - period;              // 虛線從潛艇往目的地流動
			for (int i = 0; i + 1 < pts.Count; i++)
			{
				if (dashGap.Count == pts.Count && dashGap[i + 1]) { continue; }
				Vector2 a = pts[i], b = pts[i + 1]; float l = Vector2.Distance(a, b); if (l < 1e-3f) { continue; }
				float s = run; Vector2 d = (b - a) / l; float sv = dashVis.Count == pts.Count ? Math.Min(dashVis[i], dashVis[i + 1]) : 1f; Color cs = c * sv;
				while (s < l) { float s0 = Math.Max(0f, s), s1 = Math.Min(l, s + dash); if (s1 > s0 && sv > 0.02f) { GUI.DrawLine(sb, a + d * s0, a + d * s1, cs, 0f, k * ui); } s += period; }
				run = s - l - period; run = run - MathF.Floor(run / period) * period - period;
			}
		}
	}

	// 剩下的航線：潛艇現在位置 → 這一段的終點 → 原版多段任務剩下的每一站（PathToDestination）
	private static Location RouteTo(TravelItem t, Vector2 rectAt, List<Vector2> pts)
	{
		float h = view.TopH; pts.Clear(); dashVis.Clear(); dashGap.Clear(); pts.Add(rectAt + view.Project(t.Pos, h)); dashVis.Add(1f); dashGap.Add(false);
		DashLeg(pts, rectAt, t.From, t.To, t.U, h);
		Location last = t.To; var path = t.Ms.PathToDestination;
		if (!path.IsDefault && path.Length >= 2)
		{
			int idx = path.IndexOf(t.To);
			for (int k = Math.Max(0, idx); idx >= 0 && k + 1 < path.Length; k++)
			{
				DashLeg(pts, rectAt, path[k], path[k + 1], -1f, h);
				last = path[k + 1];
			}
		}
		return last;
	}

	private static void DrawMarks(SpriteBatch sb, Map m, Rectangle rect, float ui)
	{
		if (view == null) { return; }
		EnsureLabelTextures(sb.GraphicsDevice); labelFont ??= GUIStyle.SubHeadingFont; if (labelFont == null) { return; }
		Vector2 at = rect.Location.ToVector2(), mouse = PlayerInput.MousePosition; float PU = view.TablePixels / 10f, k = 2.42f * PU / 512f, dg = 0.42f * PU, time = (float)Timing.TotalTime;
		bool tipSet = false; Location hoverAttackTarget = null; Vector2 tgB = Vector2.Zero, tgC = Vector2.Zero;
		// 站點字牌
		foreach (LabelItem it in labels)
		{
			if (it.V <= 0.01f) { continue; }
			Color col = it.M.Kind == 2 ? it.M.Tint : it.M.Kind == 3 ? EventColor : AttackColor;
			float ppm = view.PixelsPerMap(it.Pos, view.TopH), K = view.PinScale;
			Vector2 icon = at + view.Project(it.Pos, view.TopH + 0.1f * SonarView.W * K);
			float hx = (it.Units * 0.36f + 0.04f * K) * SonarView.W * ppm;
			Vector2 A = icon + new Vector2(hx, -hx), B = A + new Vector2(dg, -dg);
			var (text, units) = LabelText(it.M); float pw = Math.Min(504f, units * 54f + 66f); Vector2 C = B + new Vector2(pw * k, 0f);
			LabelCard(sb, B, k, text, units, col, it.V);
			Branch(sb, A, B, C, 3.2f * ui, col, it.V);
			if (it.M.Kind == 4) { hoverAttackTarget = it.L; tgB = B; tgC = C; }
			var box = new Rectangle((int)B.X, (int)(B.Y - 106f * k + 22f * k), (int)(pw * k), (int)(86f * k));
			if (!tipSet && box.Contains(mouse)) { m.tooltip = (new Rectangle(mouse.ToPoint(), new Point(30)), MarkTip(m, it.L, it.M), false); tipSet = true; }
		}
		// 其他移動中的派系潛艇：滑鼠移上去用派系色畫剩下的航線＋目的地圈
		foreach (TravelItem t in travels)
		{
			if (t.Attack || t.Vis < 0.05f) { continue; }
			Vector2 S = at + view.Project(t.Pos, view.TopH); if (Vector2.Distance(mouse, S) > 26f * ui) { continue; }
			Location dest = RouteTo(t, at, dashPts); float o = Math.Min(1f, t.Vis / 0.6f);
			Dashed(sb, dashPts, t.Col, o, ui); { Vector2 dr = RealPos(dest); o *= FogVisAt(dr) * view.EdgeAt(dr); }   // 目的地的提示只看目的地自己看不看得到（以前是乘上整條航線的能見度：中途穿過迷霧，目的地明明看得到，圈卻淡到不見）
			Vector2 D = at + view.Project(RealPos(dest), view.TopH); Color rc = Color.Lerp(t.Col, Color.White, 0.35f);   // 提亮一點：陣營色壓在同色系的地形上太不明顯
			// 12-21：不畫固定不動的實心圈（跟紅色潛艇的不一致、太顯眼）；紅色潛艇的目的地也用同一組波紋
			for (int n = 0; n < 2; n++)                                       // 目的地：兩道錯開半拍、往外擴散邊擴散邊淡掉的波紋（照網頁）
			{
				float ph = (time * 0.7f + n * 0.5f) % 1f, r = (13f + 24f * ph) * ui, f = 1f - ph;
				foreach (var (w, al) in new[] { (5f, 0.18f), (2.2f, 0.95f) }) { for (int i = 0; i < 32; i++) { float a0 = i * MathHelper.TwoPi / 32f, a1 = (i + 1) * MathHelper.TwoPi / 32f; GUI.DrawLine(sb, D + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * r, D + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * r, rc * (al * o * f), 0f, w * ui); } }
			}
			break;
		}
		// 遭襲：攻擊潛艇掛同一個代號；滑鼠移到潛艇、代號、目的地的圖示／圈／字牌時，沿剩下的航線亮出紅色虛線
		foreach (TravelItem t in travels)
		{
			if (!t.Attack || t.Code == null || t.Vis < 0.05f) { continue; }
			Vector2 S = at + view.Project(t.Pos, view.TopH); Color col = new Color(245, 105, 105); float o = Math.Min(1f, t.Vis / 0.55f) * (1f - gateV); if (o < 0.02f) { continue; }   // 傳送門選單開著時收起來
			string txt = "[" + t.Code + "]"; float fs = 13.2f * ui, sc = fs / Math.Max(1f, labelFont.Size); Vector2 tsz = labelFont.MeasureString(txt) * sc;
			float ph = 19.8f * ui, pw = tsz.X + 21.7f * ui; Vector2 A = S + new Vector2(7f, -7f) * ui, B = S + new Vector2(20f, -20f) * ui; float px = B.X, py = B.Y - ph;
			Plate(sb, px - 3f * ui, py - 1f * ui, pw + 2f * ui, ph + 2f * ui, 4f * ui, new Color(2, 12, 16) * (0.85f * o));
			float th = 6.6f * ui, tx = px + th * 0.85f + 4f * ui, cy = py + ph * 0.5f;
			sb.Draw(tri, new Rectangle((int)(tx - th * 0.85f), (int)(cy - th * 0.5f), (int)Math.Max(2f, th * 0.85f), (int)Math.Max(2f, th)), col * o);
			labelFont.DrawString(sb, txt, new Vector2(px + 15.1f * ui, cy - tsz.Y * 0.5f), col * o, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
			Branch(sb, A + (B - A) * 0.25f, B, B + new Vector2(pw, 0f), 0f, col, o);
			for (int i = 0; i < 14; i++) { float a0 = i * MathHelper.TwoPi / 14f, a1 = (i + 1) * MathHelper.TwoPi / 14f; GUI.DrawLine(sb, A + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * 2.6f * ui, A + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * 2.6f * ui, col * (0.9f * o), 0f, 1.1f); }
			Location tg = t.Ms.Destination; Vector2 ti = tg != null ? at + view.Project(RealPos(tg), view.TopH) : new Vector2(-1e4f), tr = tg != null ? at + view.Project(RealPos(tg), 0f) : new Vector2(-1e4f);
			bool hover = Vector2.Distance(mouse, S) < 26f * ui || (mouse.X > px - 4f && mouse.X < px + pw + 4f && mouse.Y > py - 4f && mouse.Y < py + ph + 4f) || Vector2.Distance(mouse, ti) < 30f * ui || Vector2.Distance(mouse, tr) < 30f * ui
				|| (tg == hoverAttackTarget && SegDist(mouse, tgB, tgC) < 16f * ui);
			if (hover && tg != null)
			{
				for (int n = 0; n < 2; n++)
				{
					float pq = (time * 0.7f + n * 0.5f) % 1f, rr = (13f + 24f * pq) * ui, f = 1f - pq;   // 跟陣營潛艇的目的地同一組波紋（大小、粗細、淡出都一樣），只是紅色
					foreach (var (w, al) in new[] { (5f, 0.18f), (2.2f, 0.95f) }) { for (int i = 0; i < 32; i++) { float a0 = i * MathHelper.TwoPi / 32f, a1 = (i + 1) * MathHelper.TwoPi / 32f; GUI.DrawLine(sb, ti + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * rr, ti + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * rr, col * (al * o * f), 0f, w * ui); } }
				}
			}
			if (hover) { RouteTo(t, at, dashPts); Dashed(sb, dashPts, col, o, ui); if (!tipSet && Vector2.Distance(mouse, S) < 26f * ui) { m.tooltip = (new Rectangle(mouse.ToPoint(), new Point(30)), RichString.Rich(MissionTip(t.Ms)), false); tipSet = true; } }
		}
		DrawGateNames(sb, at, ui, k, dg); DrawRim(sb, at, rect, ui, k, time);
	}

	private static float SegDist(Vector2 p, Vector2 a, Vector2 b) { Vector2 d = b - a; float l = d.LengthSquared(); float t = l < 1e-6f ? 0f : MathHelper.Clamp(Vector2.Dot(p - a, d) / l, 0f, 1f); return Vector2.Distance(p, a + d * t); }

	// 畫的時候站點座標換過了，要用真的位置
	private static Vector2 RealPos(Location l) => D(l);                    // 桌面位置（圓桌排法）
}
