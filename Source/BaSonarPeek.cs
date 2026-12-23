using System;
using System.Collections.Generic;
using System.Linq;
using Ba.MainMenu;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 點遠處的站：看它有什麼任務（12-23）。原版只有相鄰的站能點，遠處的站就算有任務也看不到內容。
// 只借用原版右邊的站點面板來顯示：不設成目的地、不能出發、不能勾任務，也不送任何東西給伺服器（多人連線時別人的畫面不受影響）。
// 相鄰的站照原版（選成目的地、上鎖的提示）。再點同一站、點自己的站或點空白處就關掉；本來有選目的地的話，面板回到目的地。
internal static partial class BaSonarMap
{
	private static Location peek; private static CampaignUI peekUI; private static bool peekReady, peekOwn; private static float leftMoved; private static double peekT0;
	internal enum PeekDo { None, Show, Close }

	// 純判斷：點到 hit（沒點到站＝null）該做什麼
	internal static PeekDo PeekRule(Location hit, Location here, Location selected, bool nextDoor, Location now)
	{
		if (hit == null || hit == here || hit == now) { return now != null ? PeekDo.Close : PeekDo.None; }
		if (nextDoor) { return now != null && hit == selected ? PeekDo.Close : PeekDo.None; }      // 相鄰的站原版自己處理；點的是已經選好的目的地：原版不會再動，由我們把面板換回去
		return PeekDo.Show;
	}

	private static void AttachPeek(Harmony h)
	{
		h.Patch(AccessTools.Method(typeof(CampaignUI), "SelectLocation"), new HarmonyMethod(AccessTools.Method(typeof(BaSonarMap), nameof(PeekSelectPrefix))));
		peekReady = true;
	}

	// 原版自己要換面板內容（選了目的地、伺服器通知、重建介面）：遠處的站就不看了。
	// 只有任務有變動時的「重新整理」例外：原版會把遠處的站跟真正的目的地混在一起，改成重列遠處的站
	private static bool PeekSelectPrefix(CampaignUI __instance, Location location, LocationConnection connection)
	{
		if (peekOwn || peek == null) { return true; }
		if (location == peek && __instance == peekUI && connection != null && !connection.Locations.Contains(location))
		{
			try { ShowPeek(__instance, location, __instance.Campaign?.GetCurrentDisplayLocation()); return false; } catch (Exception e) { PeekFail(e); return true; }
		}
		peek = null; peekUI = null; return true;
	}

	// 每次更新地圖時看一次有沒有點（滑鼠判定用原版算好的 HighlightedLocation，迷霧裡的站本來就指不到）
	private static void StepPeek(CampaignMode campaign, Map m, Location here, GUICustomComponent box, bool taken)
	{
		if (!peekReady) { return; }
		if (PlayerInput.PrimaryMouseButtonHeld()) { leftMoved += Math.Abs(PlayerInput.MouseSpeed.X) + Math.Abs(PlayerInput.MouseSpeed.Y); return; }
		float moved = leftMoved; leftMoved = 0f;
		try
		{
			if (peek != null && peekUI?.LocationInfoPanel?.Visible != true) { CampaignUI ui = peekUI; EndPeek(campaign); ui?.HideLocationInfoPanel(); }   // 傳送門選單把面板收起來了
			if (taken || !PlayerInput.PrimaryMouseButtonClicked() || moved > 8f * GUI.Scale || GUI.MouseOn != box || gateV > 0.01f || m.IsCustomElementBlocking) { return; }   // 拖曳地圖放開不算點
			Location hit = m.HighlightedLocation; bool nextDoor = hit != null && here.Connections.Any(c => c.Locations.Contains(hit));
			switch (PeekRule(hit, here, m.SelectedLocation, nextDoor, peek))
			{
				case PeekDo.Show: if (campaign.CampaignUI is CampaignUI ui) { ShowPeek(ui, hit, here); } break;
				case PeekDo.Close: EndPeek(campaign); break;
			}
		}
		catch (Exception e) { PeekFail(e); }
	}
	private static void PeekFail(Exception e) { peekReady = false; peek = null; peekUI = null; BaLog.LogError("點遠處的站看任務先停用（其他照常）：" + e.Message); }

	private static void ShowPeek(CampaignUI ui, Location l, Location here)
	{
		if (here == null || l == null || here == l) { return; }
		// 原版的面板要有一條「航線」才會列任務：臨時做一條只給它讀的，不加進地圖。陣營、海域、難度用那一站自己的
		var way = new LocationConnection(here, l) { Biome = l.Biome, LevelData = l.Biome != null ? l.LevelData : null };
		if (peek != l) { peekT0 = Timing.TotalTime; }
		peekOwn = true; try { ui.SelectLocation(l, way); } finally { peekOwn = false; }
		peek = l; peekUI = ui;
		// 勾選框拿掉（原版在這裡勾任務會改到目前這一站接的任務，還會送給伺服器）
		foreach (GUITickBox t in ui.missionTickBoxes)
		{
			t.Enabled = false; t.Visible = false;
			if (t.Parent is GUITextBlock title) { Vector4 p = title.Padding; title.Padding = new Vector4(Math.Max(0f, p.X - t.Rect.Width * 1.2f), p.Y, p.Z, p.W); }   // 標題靠回左邊
		}
		ui.missionTickBoxes.Clear();
		if (ui.missionList is GUIListBox list)
		{
			list.OnSelected = (_, _) => true;
			// 原版先寫一行「沒有任務」（指航線上沒有）再列前哨站任務；遠處的站有任務時這一行會看錯，拿掉
			List<GUIComponent> rows = list.Content.Children.ToList();
			if (rows.Count > 1 && rows[0] is GUIFrame && rows[0].UserData == null && rows.Any(r => r.UserData is Mission)) { list.Content.RemoveChild(rows[0]); if (rows[1] is GUIFrame && rows[1].UserData == null) { list.Content.RemoveChild(rows[1]); } list.UpdateDimensions(); list.UpdateScrollBarSize(); }
		}
		if (ui.StartButton != null) { ui.StartButton.Visible = false; ui.StartButton.Enabled = false; if (ui.StartButton.Parent is GUIComponent row) { row.Visible = false; } }   // 出發按鈕和「任務 3/10」整行
		ui.SelectedLevel = ui.Campaign?.Map?.SelectedConnection?.LevelData;
	}
	private static void EndPeek(CampaignMode campaign)
	{
		if (peek == null) { return; }
		CampaignUI ui = peekUI; peek = null; peekUI = null;
		if (ui != null && campaign?.CampaignUI == ui && campaign.Map is Map m) { ui.SelectLocation(m.SelectedLocation, m.SelectedConnection); }
	}

	// 正在看的站：跟選取目的地同一套框，灰白色、淡一點，不會跟目的地（淡綠）搞混
	private static readonly Color PeekColor = new Color(205, 214, 212);
	private static void DrawPeek(SpriteBatch sb)
	{
		if (peek == null || view == null || map == null || peek == map.SelectedLocation || peekUI?.LocationInfoPanel?.Visible != true) { return; }
		Vector2 real = D(peek); float a = view.EdgeAt(real) * view.BornAt(real) * (1f - gateV) * 0.8f; if (a <= 0.01f) { return; }
		float K = view.PinScale, px = 1.25f * K * SonarView.W * view.PixelsPerMap(real, view.TopH);
		DrawFrame(sb, mapRectAt + view.Project(real, view.TopH + 0.1f * SonarView.W * K), px, PeekColor * a, peekT0);
	}
}
