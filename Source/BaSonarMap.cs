using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Ba.MainMenu;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Ba.SonarMap;

// 戰役大地圖改成立體聲納台。
// 做法：官方程式在「畫」和「滑鼠判定」的那一瞬間，站點座標暫時換成 3D 畫面上的位置，結束立刻還原。
// 所以站點圖示、陣營、任務、移動中的船、信標站、獵場、鎖路、耐壓警告、通知、說明框、DLC 傳送門全部仍由官方（和 DLC）自己畫。
// 只在大地圖開著時執行；存檔資料完全不動。任何一步出錯就整個關掉，變回原版大地圖。
internal static partial class BaSonarMap
{
	private static Harmony harmony;
	private static SonarView view;
	private static byte[] shader;
	private static bool failed, ready, drawing, drawnSinceRender = true;
	private static Map map;                     // 目前這張地圖
	private static float yaw, pitch = 0.72f, waiting, pingTimer;   // 預設俯角照網頁 0.72
	private static float rightMoved; private static bool rightDragged; private static int rightUpFrames; private static Vector2? midAnchor;   // 右鍵拖曳旋轉、中鍵拖曳縮放
	// 鏡頭（照網頁）：zm＝滾輪目標（0.5～1.9；0.5＝最遠剛好到第一圈，照網頁），tableScale＝min(1,zm) 地圖在桌上的比例，push＝max(1,zm) 鏡頭往前推；camTarget＝鏡頭看的點（桌面單位）
	private const float MapScale = 0.77f;   // 12-21 定案（照網頁）：平常桌上的地圖縮成 0.77 倍，一次多看三成（工作坊留言：繪圖範圍太小，找站點困難）
	private static float zm = 1f, zt, tableScale = 1f, push = 1f; private static Vector2 camTarget, camTargetGoal; private static Location shownHere;
	// 圓桌排法（照網頁）：站點的桌面位置、鏡頭焦點（桌面座標，可以拖到帶子外的空處）
	private static SnakeLayout layout; private static readonly Dictionary<Location, Vector2> disp = new Dictionary<Location, Vector2>();
	private static Vector2 camFocus, lastOffset, subVanilla; private static bool camSynced, ourMove; private static Texture2D radField;
	private static Vector2 Van(Location l) { if (swapped) { foreach (var (sl, sp) in savedLocations) { if (sl == l) { return sp; } } } return l.MapPosition; }   // 官方座標（畫的時候站點座標換過）
	internal static Vector2 D(Location l) => disp.TryGetValue(l, out Vector2 d) ? d : layout != null ? layout.ToTable(Van(l)) : Van(l);   // 桌面位置
	private static Location lastSelected; private static Vector2 lastHeading = Vector2.UnitX;
	private static Vector2 subPosition; private static bool subPlaced;
	private static int routeCount;
	private static readonly List<SonarView.Station> stations = new List<SonarView.Station>();

	// 換座標時的備份
	private static bool swapped, swappedLines;
	private static readonly List<(Location, Vector2)> savedLocations = new List<(Location, Vector2)>();
	private static readonly List<(Vector2[], Vector2, Vector2)> savedSegments = new List<(Vector2[], Vector2, Vector2)>();
	private static readonly HashSet<Location> fogged = new HashSet<Location>(), neighbours = new HashSet<Location>(); private static bool fogFresh, hudTurn; private static Location neighboursOf; private static int neighbourCount; private static string newsTitle;
	private static Vector2 savedIndicator; private static float savedWidth; private static Sprite savedLine, savedPassedLine;

	internal static void Install()
	{
		try
		{
			string path = null;
			foreach (ContentPackage p in ContentPackageManager.EnabledPackages.All)
			{
				string f = Path.Combine(p.Dir, BaMapSettings.Shader);
				if (File.Exists(f)) { path = f; }
			}
			if (path == null) { BaLog.Note("大地圖：找不到著色器，維持原版"); return; }
			shader = File.ReadAllBytes(path);
			foreach (ContentPackage p in ContentPackageManager.EnabledPackages.All) { if (path.StartsWith(p.Dir)) { BaReporter.Find(p, Path.GetDirectoryName(path)); } }
			SelfCheck("Ba.SonarMap");
			Attach();
			BaHotkeys.Register();
			failed = false;
			BaLog.Note("大地圖：已載入");
		}
		catch (Exception e)
		{
			BaLog.LogError("大地圖沒有啟用，維持原版：" + e);
			Uninstall();
		}
	}

	// 啟動時把每個函式先編譯一遍：官方更新後如果少了我們用到的任何零件，會在這裡就丟出錯誤，於是完全不啟用、維持原版，不會等到打開地圖才當機。
	// 順便暖機，第一次打開地圖不會頓。
	internal static void SelfCheck(string prefix)
	{
		const BindingFlags all = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
		foreach (Type t in typeof(BaSonarMap).Assembly.GetTypes())
		{
			if (t.FullName == null || !t.FullName.StartsWith(prefix, StringComparison.Ordinal) || t.ContainsGenericParameters) { continue; }
			foreach (MethodBase m in t.GetMethods(all).Cast<MethodBase>().Concat(t.GetConstructors(all)))
			{
				if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) { continue; }
				try { RuntimeHelpers.PrepareMethod(m.MethodHandle); }
				catch (Exception e) { throw new InvalidOperationException($"官方更新後少了用到的零件（{t.Name}.{m.Name}）：{e.Message}", e); }
			}
		}
	}

	// 測試用主控台指令：sonarrad 0～100 直接把輻射設成地圖寬的百分比（原版 fastforwardmap 不會推進輻射）；只在單人或主持人端有效，會改到存檔
	private static DebugConsole.Command radCmd;
	private static void AddRadCommand()
	{
		if (radCmd != null) { return; }
		radCmd = new DebugConsole.Command("sonarrad", "sonarrad [0-100]: 測試用，把木星輻射設成地圖寬的百分比（立體聲納世界地圖）。會改到存檔，請用測試戰役。", args =>
		{
			var rmap = GameMain.GameSession?.Campaign?.Map;
			if (GameMain.Client != null) { DebugConsole.ThrowError("sonarrad 只能在單人戰役或主持人端用。"); return; }
			if (rmap?.Radiation == null || !rmap.Radiation.Enabled) { DebugConsole.ThrowError("這個戰役沒有開啟木星輻射。"); return; }
			if (args.Length == 0 || !float.TryParse(args[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float pct)) { DebugConsole.ThrowError("用法：sonarrad 0～100"); return; }
			rmap.Radiation.Amount = MathHelper.Clamp(pct, 0f, 100f) / 100f * rmap.Width;
			DebugConsole.NewMessage($"輻射已設為 {MathHelper.Clamp(pct, 0f, 100f):0}%", Color.LightGreen);
		});
		DebugConsole.Commands.Add(radCmd);
	}

	private static void Attach()
	{
		harmony = new Harmony(BaMapSettings.HarmonyId);
		try { AddRadCommand(); } catch { }
		Type t = typeof(BaSonarMap);
		HarmonyMethod M(string n) => new HarmonyMethod(AccessTools.Method(t, n));
		harmony.Patch(AccessTools.Method(typeof(Map), "Update"), M(nameof(UpdatePrefix)), null, M(nameof(UpdateTranspiler)), M(nameof(UpdateFinalizer)), null);
		harmony.Patch(AccessTools.Method(typeof(Map), "Draw"), M(nameof(DrawPrefix)), null, null, M(nameof(DrawFinalizer)), null);
		harmony.Patch(AccessTools.Method(typeof(Map), "ClampDrawOffset"), M(nameof(ClampPrefix)));
		harmony.Patch(AccessTools.Method(typeof(Map), "IsInFogOfWar"), M(nameof(FogPrefix)));
		harmony.Patch(AccessTools.Method(typeof(Map), "DrawNoise"), M(nameof(BackgroundPrefix)));
		harmony.Patch(AccessTools.Method(typeof(Radiation), "Draw"), M(nameof(RadiationPrefix)));
		harmony.Patch(AccessTools.Method(typeof(Map), "DrawDecorativeHUD"), M(nameof(HudPrefix)));
		harmony.Patch(AccessTools.Method(typeof(Map), "DrawNotifications"), M(nameof(NewsPrefix)));
		harmony.Patch(AccessTools.PropertySetter(typeof(CampaignMode), "ShowCampaignUI"), M(nameof(ShowUIPrefix)), M(nameof(ClosedPostfix)));
		try { AttachMarks(harmony); } catch (Exception e) { BaLog.LogError("站點標記維持原版圖示：" + e.Message); }   // 接不上只少字牌和圖示染色，大地圖照常
		try { AttachPeek(harmony); } catch (Exception e) { BaLog.LogError("遠處的站照原版不能點：" + e.Message); }
		try { BaLeaveButton.Attach(harmony); } catch (Exception e) { BaLog.LogError("離開按鈕維持原版：" + e.Message); }   // 按鈕接不上只退回原版按鈕，大地圖照常   // 哨站上方的離開按鈕與準備確認換成大地圖風格
	}

	internal static void Uninstall()
	{
		Restore(); ShowOriginalNews();
		try { EndPeek(GameMain.GameSession?.Campaign); } catch { }          // 正在看遠處的站：面板先還給原版
		harmony?.UnpatchSelf(); harmony = null;
		try { if (radCmd != null) { DebugConsole.Commands.Remove(radCmd); radCmd = null; } } catch { }
		view?.Dispose(); view = null; map = null; ready = false; peek = null; peekUI = null; peekReady = false;
		try { BaReporter.Dispose(); } catch { }
		try { BaLeaveButton.Dispose(); } catch { }
		try { DisposeSelect(); } catch { }
		BaHotkeys.Forget();
		eyeIcon?.Dispose(); eyeIcon = null; eyeFailed = false;
		zoneGlow?.Dispose(); zoneLine?.Dispose(); zoneGlow = zoneLine = null; zoneShown = -1; zoneAge = -1f;
		radField?.Dispose(); radField = null; layout = null; disp.Clear();
		plate?.Dispose(); tri?.Dispose(); plate = tri = null; labels.Clear(); travels.Clear(); paths.Clear(); marks.Clear(); newsLit.Clear(); newsClock = -1; marksFor = null; DisposeIcons(); gateNames.Clear(); gateV = 0f; gateClock = -1; gateFor = null;
	}

	// 戰役介面關掉的那一刻（不是每格檢查）：放掉畫布
	private static bool recenter = true;
	private static bool closeBlocked;   // 右鍵關地圖被擋下時，後面的「地圖關掉」收尾也不能跑（不然會重播開機動畫）
	private static void ClosedPostfix(bool value)
	{
		if (closeBlocked) { closeBlocked = false; return; }
		if (!value) { recenter = true; }   // 關掉地圖：下次打開鏡頭從潛艇開始
		if (!value) { rightDragged = false; rightMoved = 0f; rightUpAt = -1; midAnchor = null; }
		if (!value && peek != null) { try { EndPeek(GameMain.GameSession?.Campaign); } catch (Exception e) { PeekFail(e); } }
		if (value || view == null) { return; }
		ready = false; drawnSinceRender = true; intervals = 0; lastDraw = 0;
		try { view.ReleaseTargets(); } catch (Exception e) { Fail(e); }
	}

	// ───────── 弱電腦自動降畫質 ─────────
	// 開著地圖時連續約兩秒低於 36 張，就降一級；降了沒有比較順，代表不是地圖拖慢的，退回原本畫質並且不再嘗試
	private static int intervals; private static long lastDraw; private static double intervalSum, before; private static bool settled;

	// （12-21：「模組設置」的畫質選項和記住等級做過又收回；那一版在 備份_v5\畫質系統_已收回）
	private static void Adapt()
	{
		if (settled) { return; }
		if (!GameMain.WindowActive) { intervals = 0; intervalSum = 0.0; lastDraw = 0; return; }      // 切到別的視窗時遊戲本來就會變慢
		long now = System.Diagnostics.Stopwatch.GetTimestamp(); double ms = lastDraw == 0 ? 0.0 : (now - lastDraw) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; lastDraw = now;
		if (ms <= 0.0 || ms > 250.0) { return; }
		intervalSum += ms; if (++intervals < 70) { return; }
		double average = intervalSum / intervals; intervals = 0; intervalSum = 0.0;
		if (before > 0.0 && average > before * 0.92) { view.Quality--; settled = true; return; }
		before = 0.0; int limit = GameSettings.CurrentConfig.Graphics.FrameLimit;
		if (average < 28.0 || view.Quality >= 2 || (limit > 0 && limit <= 40)) { return; }
		before = average; view.Quality++;
	}

	private static void Fail(Exception e)
	{
		Restore(); ShowOriginalNews(); drawing = false; ready = false; failed = true;
		try { view?.Dispose(); } catch { }
		view = null;
		BaLog.LogError("大地圖出錯，已變回原版（開著大地圖按切換鍵可以再試一次，預設 F8）：" + e);
	}

	// ───────── 快捷鍵：原版大地圖／立體聲納地圖互換 ─────────
	// 只在大地圖開著時檢查（官方每格更新大地圖時才會經過這裡），不另外掛任何每格執行的東西；正在打字時不算。
	// 切到原版＝走跟出錯時同一條路（還原座標、放回官方新聞列、之後全部由官方畫），只是畫布留著；
	// 切回來＝當成剛開地圖重新準備一次。出錯退回原版之後也可以按同一個鍵再試一次。
	private static void ToggleKey()
	{
		if (!BaHotkeys.Hit(BaHotkeys.Vanilla)) { return; }
		if (failed)
		{
			failed = false; map = null; ready = false; drawing = false; recenter = true;
			BaLog.Note("大地圖：已切回立體聲納地圖");
		}
		else
		{
			try { EndPeek(GameMain.GameSession?.Campaign); } catch { } Restore(); ShowOriginalNews(); drawing = false; ready = false; failed = true; updating = hovering = false;
			try { view?.ReleaseTargets(); } catch { }
			BaLog.Note("大地圖：已切到原版，切回的鍵：" + BaHotkeys.Vanilla);
		}
	}

	// ───────── 換座標／還原 ─────────
	private static Vector2 ToMapSpace(Vector2 position, float height, Rectangle rect, Vector2 viewOffset, float zoom)
	{
		Vector2 screen = rect.Location.ToVector2() + view.Project(position, height);
		return (screen - new Vector2(rect.Center.X, rect.Center.Y)) / zoom - viewOffset;
	}

	private static void Swap(Map m, Rectangle rect, Vector2 viewOffset, bool lines)
	{
		Restore();
		if (!lines || !fogFresh)      // 同一格裡更新算過的，繪製直接沿用
		{
			fogged.Clear();
			foreach (Location l in m.Locations) { if (m.IsInFogOfWar(l)) { fogged.Add(l); } }
		}
		fogFresh = !lines;
		float zoom = m.zoom;
		savedIndicator = m.currLocationIndicatorPos;
		savedLocations.Clear(); savedSegments.Clear(); savedScreen.Clear(); iconCursor = 0; rectCursor = 0; iconLast = null; iconHidden = null; shortLoc = null; mapRectAt = rect.Location.ToVector2();
		swapped = true; swappedLines = lines; float top = view.TopH;
		if (lines)
		{
			foreach (LocationConnection c in m.Connections)
			{
				Vector2 a = c.Locations[0].MapPosition, ab = c.Locations[1].MapPosition - a; float length = Math.Max(ab.LengthSquared(), 1e-3f);
				foreach (Vector2[] s in c.CrackSegments)
				{
					savedSegments.Add((s, s[0], s[1]));
					for (int i = 0; i < 2; i++)
					{
						s[i] = ToMapSpace(SonarView.PathAt(PathOf(c), MathHelper.Clamp(Vector2.Dot(s[i] - a, ab) / length, 0f, 1f)), top, rect, viewOffset, zoom);   // 航線上的官方圖示：照桌面位置（線本身改由 3D 虛線畫）
					}
				}
			}
			savedWidth = m.generationParams.LocationConnectionWidth;
			m.generationParams.LocationConnectionWidth = Math.Max(2f, savedWidth * 0.5f);
			savedLine = m.generationParams.ConnectionSprite; savedPassedLine = m.generationParams.PassedConnectionSprite;
			m.generationParams.ConnectionSprite = null; m.generationParams.PassedConnectionSprite = null;      // 官方的航線圖不畫（官方程式遇到沒有圖會跳過線、照畫圖示）
			m.currLocationIndicatorPos = ToMapSpace(layout != null ? layout.ToTable(savedIndicator) : savedIndicator, top, rect, viewOffset, zoom);
		}
		foreach (Location l in m.Locations)
		{
			Vector2 dl = D(l); savedLocations.Add((l, l.MapPosition)); savedScreen.Add(rect.Location.ToVector2() + view.Project(dl, top));
			l.MapPosition = ToMapSpace(dl, top, rect, viewOffset, zoom);
		}
	}

	// 中途也會被官方程式呼叫（換成選站點、DLC 掛勾之前），所以可以重複呼叫
	internal static void Restore()
	{
		if (!swapped) { return; }
		swapped = false;
		foreach (var (l, p) in savedLocations) { l.MapPosition = p; }
		foreach (var (s, a, b) in savedSegments) { s[0] = a; s[1] = b; }
		if (swappedLines && map != null) { map.generationParams.LocationConnectionWidth = savedWidth; map.generationParams.ConnectionSprite = savedLine; map.generationParams.PassedConnectionSprite = savedPassedLine; }
		if (map != null) { map.currLocationIndicatorPos = savedIndicator; }
		savedLocations.Clear(); savedSegments.Clear();
	}

	// ───────── 閒置自轉 ─────────
	// 滑鼠鍵盤都沒動 15 秒後慢慢轉，一碰就停在當下的角度；已選目的地、正在看站點說明、鏡頭自己移動時不轉
	private const float IdleSeconds = 10f, IdleSpeed = 0.05f;      // 閒置 10 秒開始轉，約兩分鐘一圈
	private static float idle, spin; private static double lastIdleUpdate = -99;

	private static void IdleSpin(Map m, Location here, float delta)
	{
		double now = Timing.TotalTime; bool opened = now - lastIdleUpdate > 1.0; lastIdleUpdate = now;
		bool touched = PlayerInput.MouseSpeed != Vector2.Zero || PlayerInput.ScrollWheelSpeed != 0 || PlayerInput.PrimaryMouseButtonHeld() || PlayerInput.SecondaryMouseButtonHeld()
			|| PlayerInput.MidButtonHeld() || PlayerInput.GetKeyboardState.GetPressedKeys().Length > 0;
		bool busy = peek != null || (m.SelectedLocation != null && m.SelectedLocation != here) || m.mapAnimQueue.Count > 0 || (spin <= 0f && m.HighlightedLocation != null);
		if (opened || touched || busy) { idle = 0f; spin = 0f; return; }
		idle += delta;
		if (idle < IdleSeconds) { return; }
		spin = Math.Min(spin + delta * IdleSpeed / 3f, IdleSpeed);      // 三秒內慢慢加速
		yaw = MathHelper.WrapAngle(yaw + spin * delta);
		m.HighlightedLocation = null;                                    // 轉動時站點經過滑鼠底下，不要一直跳說明框
	}

	// ───────── 更新 ─────────
	private static Vector2 offsetBefore; private static bool updating, hovering; private static Vector2 indicatorBefore;

	private static void UpdatePrefix(Map __instance, CampaignMode campaign, GUICustomComponent mapContainer)
	{
		updating = hovering = false;
		if (campaign != null && mapContainer != null) { try { ToggleKey(); } catch (Exception e) { Fail(e); } }
		if (failed || campaign == null || mapContainer == null || mapContainer.Rect.Width < 64 || mapContainer.Rect.Height < 64) { return; }
		try
		{
			Location here = campaign.GetCurrentDisplayLocation();
			if (here == null) { return; }
			updating = true;
			if (map != __instance) { Prepare(__instance); }
			offsetBefore = __instance.DrawOffset; indicatorBefore = __instance.currLocationIndicatorPos;
			// 剛到新站點（官方要用真座標清迷霧）或鏡頭正在自己移動時，這一刻不換
			if (!ready || !here.Discovered || __instance.mapAnimQueue.Count > 0) { return; }
			Swap(__instance, mapContainer.Rect, __instance.DrawOffset + __instance.drawOffsetNoise, lines: false);
			hovering = true;
		}
		catch (Exception e) { updating = false; Fail(e); }
	}

	// 滑鼠判定一結束就還原：在「選定站點」的通知和 DLC 掛勾之前各插一次，別人的程式永遠只看到真座標
	private static IEnumerable<CodeInstruction> UpdateTranspiler(IEnumerable<CodeInstruction> instructions)
	{
		MethodInfo restore = AccessTools.Method(typeof(BaSonarMap), nameof(Restore));
		int select = 0, hooks = 0;
		foreach (CodeInstruction c in instructions)
		{
			bool isSelect = c.opcode == OpCodes.Ldfld && c.operand is FieldInfo f && f.Name == "OnLocationSelected";
			bool isHook = c.operand is MethodInfo m && m.Name == "GetHooks" && m.IsGenericMethod && m.GetGenericArguments()[0].Name == "PluginCampaignMapUpdateDelegate";
			if (isSelect || isHook)
			{
				if (isSelect) { select++; } else { hooks++; }
				var call = new CodeInstruction(OpCodes.Call, restore);
				call.labels.AddRange(c.labels); c.labels.Clear();
				yield return call;
			}
			yield return c;
		}
		if (select == 0 || hooks == 0) { throw new InvalidOperationException($"官方大地圖的寫法變了（{select}/{hooks}）"); }
	}

	private static void UpdateFinalizer(Map __instance, CampaignMode campaign, float deltaTime, GUICustomComponent mapContainer)
	{
		Restore();
		if (!updating || failed) { return; }
		updating = false;
		try
		{
			Map m = __instance; Location here = campaign.GetCurrentDisplayLocation();
			if (here == null) { return; }
			Vector2 sub = SubPosition(here, out Vector2 indicator); subVanilla = sub; sub = SubOnTable(here, sub);
			if (recenter && layout != null) { recenter = false; camFocus = sub; m.DrawOffset = -layout.ToMap(camFocus); ourMove = true; freeView = true; anchOn = false; glideT = -1f; }   // 打開地圖時鏡頭置中在自己的潛艇
			if (hovering)
			{
				// 指標位置照官方公式用真座標重算
				m.currLocationIndicatorPos = Vector2.Lerp(indicatorBefore, indicator, deltaTime);
				Vector2 moved = (m.DrawOffset - offsetBefore) * m.zoom;
				bool rightHeld = PlayerInput.SecondaryMouseButtonHeld() || PlayerInput.MidButtonHeld();   // 按住右鍵或中鍵＝旋轉（照網頁；原版中鍵平移改掉）；滾輪上下滾＝縮放
				if (rightHeld && (GUI.MouseOn == mapContainer || rightDragged))
				{
					// 右鍵或中鍵按住拖曳＝旋轉（照網頁）；大地圖裡右鍵不關地圖，關地圖用 Esc
					Vector2 s = PlayerInput.MouseSpeed; rightMoved += Math.Abs(s.X) + Math.Abs(s.Y); if (rightMoved > 6f) { rightDragged = true; }
					anchOn = false; yaw = MathHelper.WrapAngle(yaw - s.X * 0.007f); pitch = MathHelper.Clamp(pitch + s.Y * 0.005f, 0.28f, 1.45f);   // 照網頁的轉速和俯仰範圍
					m.DrawOffset = offsetBefore;
				}
				else if (moved != Vector2.Zero && layout != null)
				{
					DragCamera(m, moved);
				}
			}
			StepGlide(m, sub, deltaTime);
			if (PlayerInput.ScrollWheelSpeed != 0 && GUI.MouseOn == mapContainer) { ZoomAt(zm * MathF.Exp(MathHelper.Clamp(PlayerInput.ScrollWheelSpeed, -120, 120) * 0.0016f), PlayerInput.MousePosition - mapContainer.Rect.Location.ToVector2()); }
			if (PlayerInput.SecondaryMouseButtonHeld() || PlayerInput.MidButtonHeld()) { rightUpFrames = 0; rightUpAt = -1; } else if (rightDragged || rightMoved > 0f) { if (++rightUpFrames > 3) { rightDragged = false; rightMoved = 0f; rightUpAt = -1; } }
			if (!PlayerInput.PrimaryMouseButtonHeld()) { PullBack(m, deltaTime); }   // 照網頁：超出活動範圍時鏡頭平滑彈回
			if (BaHotkeys.Hit(BaHotkeys.Home)) { GoHome(); }   // 熱鍵（預設空白鍵）：鏡頭滑回自己的潛艇
			BaReporter.UpdateButton(GUI.IsMouseOn(mapContainer), deltaTime);
			bool poked = false;
			if (GUI.MouseOn == mapContainer && PlayerInput.PrimaryMouseButtonClicked() && m.HighlightedLocation == null)
			{
				Vector2 at = PlayerInput.MousePosition - new Vector2(mapContainer.Rect.X + BaReporter.Left * GUI.Scale, mapContainer.Rect.Bottom - GUI.IntScale(40f) - BaReporter.Size * GUI.Scale);
				if (at.X >= 0f && at.Y >= 0f && at.X <= BaReporter.Size * GUI.Scale && at.Y <= BaReporter.Size * GUI.Scale) { BaReporter.Poke(); poked = true; }
			}
			StepPeek(campaign, m, here, mapContainer, poked);
			m.DrawOffset = OwnClamp(m, m.DrawOffset); if (ourMove) { lastOffset = m.DrawOffset; ourMove = false; }
			IdleSpin(m, here, deltaTime);
			waiting += deltaTime;
			if (drawnSinceRender || !ready) { RenderView(m, campaign, here, sub, mapContainer.Rect); }
		}
		catch (Exception e) { Fail(e); }
	}

	private static Vector2 SubOnTable(Location here, Vector2 v)
	{
		if (layout == null) { return v; }
		Level level = Level.Loaded;
		return D(here);                                                    // 潛艇就在所在的站點上（航道關卡走到頭、跳出選目的地時也是：已經到站）
	}

	private static Vector2 SubPosition(Location here, out Vector2 indicator)
	{
		Level level = Level.Loaded;
		if (level?.Type == LevelData.LevelType.LocationConnection && level.StartLocation != null && level.EndLocation != null)
		{
			bool atStart = here == level.StartLocation; Vector2 start = atStart ? level.StartLocation.MapPosition : level.EndLocation.MapPosition;
			Vector2 diff = level.EndLocation.MapPosition - level.StartLocation.MapPosition;
			indicator = start + Vector2.Normalize(diff) * Math.Min(100f, diff.Length() * 0.2f) * (atStart ? 1f : -1f);
			return indicator;
		}
		indicator = here.MapPosition + Vector2.UnitY * 35f;
		return here.MapPosition;
	}

	// 照網頁 zoomAt：拉近時滑鼠底下那一點留在原處、鏡頭往那裡推；拉回原本大小時鏡頭回到中心
	// 右鍵拖曳旋轉後放開，不算「右鍵點一下」（原版戰役會用它關地圖；Esc 照樣能關）
	private static double rightUpAt = -1;
	// 在大地圖分頁時右鍵只用來按住旋轉，不再關地圖（原版放開右鍵就關）；關地圖用 Esc，其他分頁照原版
	private static bool ShowUIPrefix(CampaignMode __instance, bool value)
	{
		if (value || failed || PlayerInput.KeyHit(Microsoft.Xna.Framework.Input.Keys.Escape)) { return true; }   // 原版大地圖時右鍵照原版關地圖
		bool block = PlayerInput.SecondaryMouseButtonClicked() && __instance?.CampaignUI?.SelectedTab == CampaignMode.InteractionType.Map;
		closeBlocked = block; return !block;
	}

	// ───── 縮放與鏡頭 ─────
	// 滾輪直通整張戰役（12-22，照網頁）：沒有另外的「看整張戰役」模式。滾輪往回滾的下限 zMin＝整張戰役剛好在桌面裡（左上角的捷徑按鈕 12-22拿掉）。
	// 縮放一律以滑鼠指的那一點為準（12-22：拉近時總是往潛艇滑）：滾輪那一刻記下滑鼠的位置（anchPixel）和它指著地圖上的哪一點（anchMap），之後每張畫面都把地圖平移到那一點還在滑鼠底下（StepCamera）。
	// 比的是站點圖示浮著的那一層高度（IconH），不是地面：玩家指的是圖示，比地面的話拉近時圖示會跑掉。
	// 拉近時完全不往別處拉；只有往回滾拉遠時（freeView＝false）才把鏡頭收向戰役正中央（PullBack），所以滾到底一定看得到整張。
	// 回到潛艇（熱鍵，預設空白鍵）：只置中、不動縮放和旋轉；1 秒滑過去（柔和起步、之後一路減速）。
	private static float zMin = 0.5f, glideT = -1f, anchAge, farZoom = 0.5f; private static bool freeView = true, anchOn; private static Vector2 glideFrom, anchPixel, anchMap; private static SnakeLayout farFor;
	private static float IconH => view.TopH + 0.1f * SonarView.W * view.PinScale;
	private static void GoHome() { glideFrom = camFocus; glideT = 0f; freeView = true; anchOn = false; camTargetGoal = Vector2.Zero; }
	private static void StepGlide(Map m, Vector2 sub, float dt)
	{
		zMin = Math.Min(0.5f, OverZoom() / MapScale); if (zm < zMin) { zm = zMin; }
		if (layout == null || glideT < 0f) { return; }
		glideT += dt; float u = Math.Min(1f, glideT / 1f), q = Math.Min(1f, u / 0.45f), e = (1f - MathF.Pow(1f - u, 2.4f)) * (q * q * (3f - 2f * q));   // 照網頁的滑行曲線
		camFocus = Vector2.Lerp(glideFrom, sub, e); if (u >= 1f) { glideT = -1f; }
		m.DrawOffset = -layout.ToMap(camFocus); ourMove = true;
	}
	// 鏡頭的活動範圍：平常是整個戰役圓；往回滾拉遠時範圍跟著縮，縮到最遠就是戰役正中央。超出時平滑收回來
	// 玩家自己動手拖就照玩家的（12-22：判定太嚴苛，一拖就被校正回中心）：拖過之後不再往中央收，到下次往回滾為止。拖到戰役邊緣就停住：不出界、也不彈回（再放寬就直接出界了）
	private static void DragCamera(Map m, Vector2 pixels)
	{
		glideT = -1f; anchOn = false; freeView = true; camFocus -= view.DragToMap(pixels);
		Vector2 c = layout.Center; float cap = layout.R * SonarView.W; if (Vector2.Distance(camFocus, c) > cap) { camFocus = c + Vector2.Normalize(camFocus - c) * cap; }
		m.DrawOffset = -layout.ToMap(camFocus); ourMove = true;
	}
	private static void PullBack(Map m, float dt)
	{
		if (layout == null || glideT >= 0f) { return; }
		Vector2 c = layout.Center; float r = layout.R * SonarView.W, d = Vector2.Distance(camFocus, c);
		if (!freeView) { float a = 1f / MapScale, b = 1f / (zMin * MapScale); r *= 1f - MathHelper.Clamp((1f / Math.Max(0.01f, tableScale) - a) / Math.Max(0.001f, b - a), 0f, 1f); }
		if (d <= r + 0.01f) { return; }
		Vector2 move = (c + (camFocus - c) * (r / d) - camFocus) * (1f - MathF.Exp(-dt * 8f));
		camFocus += move; if (anchOn) { anchMap += move; }
		m.DrawOffset = -layout.ToMap(camFocus); ourMove = true;
	}
	private static void Anchor(Vector2 mouse)
	{
		float h = IconH; anchPixel = mouse; anchMap = view.Unproject(mouse, h); anchAge = 0f; anchOn = true;
		Vector2 p = anchMap - view.Focus; float far = p.Length();
		if (far > view.Radius) { anchMap = view.Focus + p * (view.Radius / far); anchPixel = view.Project(anchMap, h); }   // 指到桌面外：用桌緣上同方向的那一點
	}
	// 這一張畫面的鏡頭（照網頁）：滾輪後 0.8 秒內跟得快，其他時候慢慢跟；拉回原本大小時鏡頭回到桌面中心
	private static void StepCamera(Map m, int width, int height, float delta)
	{
		zt -= delta; float kq = zt > 0f ? 1f - MathF.Exp(-delta * 9f) : 1f - MathF.Exp(-delta * 3f);
		if (zm <= 1.001f) { camTargetGoal = Vector2.Zero; }
		float sGoal = Math.Min(1f, zm) * MapScale, pGoal = Math.Max(1f, zm);   // 平常桌上的地圖是 0.77 倍（照網頁）；滾到最遠（zMin）剛好是整張戰役
		if (!ready) { tableScale = sGoal; push = pGoal; camTarget = camTargetGoal; }
		tableScale += (sGoal - tableScale) * kq; push += (pGoal - push) * kq; camTarget += (camTargetGoal - camTarget) * kq;
		if (!camSynced || m.DrawOffset != lastOffset) { camFocus = layout != null ? layout.ToTable(-m.DrawOffset) : -m.DrawOffset; lastOffset = m.DrawOffset; camSynced = true; anchOn = false; glideT = -1f; freeView = true; }   // 官方自己移動鏡頭時（打開地圖、抵達、DLC 傳送門選單選了目的地）跟著換
		view.SetView(width, height, camFocus, tableScale, push, camTarget, yaw, pitch);
		if (!anchOn) { return; }
		camFocus += anchMap - view.Unproject(anchPixel, IconH);                // 滑鼠指的那一點留在滑鼠底下
		m.DrawOffset = OwnClamp(m, layout != null ? -layout.ToMap(camFocus) : -camFocus); lastOffset = m.DrawOffset;
		view.SetView(width, height, camFocus, tableScale, push, camTarget, yaw, pitch);
		anchAge += delta;
		if (anchAge > 3f || (Math.Abs(sGoal - tableScale) < 1e-4f && Math.Abs(pGoal - push) < 1e-3f && Vector2.DistanceSquared(camTargetGoal, camTarget) < 1e-7f)) { anchOn = false; }
	}
	private static float OverZoom()
	{
		if (layout == null || map == null) { return 0.5f * MapScale; }
		if (farFor == layout) { return farZoom; }                              // 站點排法沒變就不用重算
		float far = 1f; Vector2 c = layout.Center; foreach (Location l in map.Locations) { far = Math.Max(far, Vector2.Distance(D(l), c)); }
		farFor = layout; farZoom = MathHelper.Clamp(9.2f * SonarView.W / far, 0.05f, 1f); return farZoom;
	}
	private static void ZoomAt(float v, Vector2 mouse)
	{
		if (view == null) { return; }
		Anchor(mouse); glideT = -1f; freeView = v > zm;                        // 拉近：滑鼠指哪裡就看哪裡；往回滾才把鏡頭收向戰役正中央
		float old = Math.Max(1f, zm); zm = MathHelper.Clamp(v, zMin, 1.9f); zt = 0.8f; float now = Math.Max(1f, zm);
		if (now <= 1.001f) { camTargetGoal = Vector2.Zero; return; }
		Vector2 p = view.TablePoint(mouse); camTargetGoal = p + (camTargetGoal - p) * (old / now);
		if (camTargetGoal.Length() > 0.9f) { camTargetGoal *= 0.9f / camTargetGoal.Length(); }
	}

	private static Vector2 OwnClamp(Map m, Vector2 offset) => new Vector2(MathHelper.Clamp(offset.X, -m.Width, 0f), MathHelper.Clamp(offset.Y, -m.Height, 0f));

	// ───────── 地圖資料 → 3D 畫面 ─────────
	private static readonly Dictionary<string, Vector3> biomeColors = new Dictionary<string, Vector3>
	{
		["coldcaverns"] = new Vector3(0.24f, 0.55f, 0.70f), ["europanridge"] = new Vector3(0.22f, 0.56f, 0.56f), ["theaphoticplateau"] = new Vector3(0.22f, 0.40f, 0.66f),
		["thegreatsea"] = new Vector3(0.32f, 0.34f, 0.66f), ["hydrothermalwastes"] = new Vector3(0.66f, 0.34f, 0.22f), ["endzone"] = new Vector3(0.52f, 0.20f, 0.22f)
	};

	// 地形配色用的海域編號（照網頁：寒冷深穴 0、歐羅巴海脊 1、無光海原 2、淵洋 3、熱液廢土 4；歐羅巴之眼那段跟熱液廢土同色）
	private static readonly Dictionary<string, float> biomeIndex = new Dictionary<string, float>
	{
		["coldcaverns"] = 0f, ["europanridge"] = 1f, ["theaphoticplateau"] = 2f, ["thegreatsea"] = 3f, ["hydrothermalwastes"] = 4f, ["endzone"] = 4f
	};
	private static float IndexOf(Biome biome) => biomeIndex.TryGetValue(biome?.Identifier.Value?.ToLowerInvariant() ?? "", out float i) ? i : 2f;

	private static Vector3 ColorOf(Biome biome)
	{
		string id = biome?.Identifier.Value?.ToLowerInvariant() ?? "";
		if (biomeColors.TryGetValue(id, out Vector3 c)) { return c; }
		int h = 0; foreach (char x in id) { h = unchecked(h * 31 + x); }                 // 其他模組的海域：固定給一個不刺眼的顏色
		float a = (h & 0xFFFF) / 65535f * MathHelper.TwoPi;
		return new Vector3(0.40f + 0.16f * MathF.Cos(a), 0.42f + 0.14f * MathF.Cos(a + 2.1f), 0.50f + 0.18f * MathF.Cos(a + 4.2f));
	}

	private static void Prepare(Map m)
	{
		Restore();
		map = m; ready = false; subPlaced = false; paths.Clear(); marksFor = null; zoneShown = -1; zoneAge = -1f; idle = spin = 0f; fogFresh = false; neighboursOf = null; newsTitle = null; pingTimer = 0f; routeCount = -1;
		view ??= new SonarView(GameMain.Instance.GraphicsDevice, shader);
		view.ClearTerrain(); view.MapHeight = m.Height; view.PingAge = 99f;
		const float step = 40f; int n = (int)((m.Width + 2400f) / step) + 2; var table = new Vector3[n]; var indexTable = new float[n];
		var known = m.Locations.Where(l => l.Biome != null).Select(l => (l.MapPosition.X, ColorOf(l.Biome), IndexOf(l.Biome))).ToArray();
		for (int i = 0; i < n; i++)
		{
			float x = i * step - 1200f, sum = 1e-9f, b = 0f; Vector3 c = Vector3.Zero; float nearest = float.MaxValue; Vector3 fallback = new Vector3(0.24f, 0.55f, 0.66f); float fallbackIndex = 2f;
			foreach (var (lx, lc, li) in known)
			{
				float d = Math.Abs(lx - x); if (d < nearest) { nearest = d; fallback = lc; fallbackIndex = li; }
				float w = MathF.Exp(-d * d / 14400f); sum += w; c += lc * w; b += li * w;
			}
			table[i] = sum > 1e-5f ? c / sum : fallback; indexTable[i] = sum > 1e-5f ? b / sum : fallbackIndex;
		}
		view.BiomeColor = x =>
		{
			float f = MathHelper.Clamp((x + 1200f) / step, 0f, n - 1.001f); int i = (int)f;
			return Vector3.Lerp(table[i], table[i + 1], f - i);
		};
		view.BiomeIndex = x =>
		{
			float f = MathHelper.Clamp((x + 1200f) / step, 0f, n - 1.001f); int i = (int)f;
			return MathHelper.Lerp(indexTable[i], indexTable[i + 1], f - i);
		};
		var number = new Dictionary<Location, int>(); foreach (Location l in m.Locations) { number[l] = number.Count; }
		layout = new SnakeLayout(m.Width, m.Height, SonarView.W, number.Keys.Select(l => l.MapPosition).ToArray(), m.Connections.Where(c => number.ContainsKey(c.Locations[0]) && number.ContainsKey(c.Locations[1])).Select(c => (number[c.Locations[0]], number[c.Locations[1]])).ToArray(), SnakeLayout.Pick(m.Seed, number.Keys.Max(l => l.MapPosition.X) - number.Keys.Min(l => l.MapPosition.X), m.Height));
		disp.Clear(); camSynced = false;
		var fieldStations = new List<(Vector2, float, int)>();
		foreach (var (l, i) in number) { Vector2 d = layout.Placed(i); disp[l] = d; fieldStations.Add((d, l.MapPosition.X, Math.Clamp((int)(l.MapPosition.X / (m.Width / 6f)), 0, 4))); }
		layout.BuildFields(fieldStations);
		view.MapHeight = layout.Size; view.TableSize = layout.Size; view.TableUnits = layout.Units; view.RadWidth = m.Width; view.ZoneAt = layout.ZoneAt;
		radField?.Dispose(); radField = new Texture2D(GameMain.Instance.GraphicsDevice, SnakeLayout.Grid, SnakeLayout.Grid, false, SurfaceFormat.HalfVector4);   // R＝戰役進度、G＝該打開的視野、B＝已經打開的視野
		ResetFog();
		view.RadField = radField;
		Vector2 tile = m.mapTiles[0, 0].size * m.generationParams.MapTileScale;
		view.Discovered = q =>
		{
			Vector2 p = layout.ToMap(q);                                     // 迷霧照官方座標查
			bool[,] d = m.tileDiscovered; int w = d.GetLength(0), h = d.GetLength(1);
			float fx = p.X / tile.X - 0.5f, fy = p.Y / tile.Y - 0.5f; int x = (int)MathF.Floor(fx), y = (int)MathF.Floor(fy); fx -= x; fy -= y;
			float At(int a, int b) => d[Math.Clamp(a, 0, w - 1), Math.Clamp(b, 0, h - 1)] ? 1f : 0f;
			return MathHelper.Lerp(MathHelper.Lerp(At(x, y), At(x + 1, y), fx), MathHelper.Lerp(At(x, y + 1), At(x + 1, y + 1), fx), fy);
		};
	}

	// ───── 戰爭迷霧（照網頁）─────
	// 每個看得到的站點（照原版規則）是一個視野來源：去過的站周圍 10 單位全開、到 15 淡完（＝聲納範圍；12-21要原本 5／7.5 的兩倍，相鄰站 5／10）；
	// 相鄰但沒去過的站 2.5 全開、到 5 淡完。貼圖 G＝該打開的視野（fogTarget）、B＝已經打開的（fogBase）。
	// 新的區域像即時戰略遊戲那樣由聲納掃出來：到站後第一次打開地圖，等開機演出跑完發一次主動聲納，
	// 聲納波推到、或順時針掃描線掃過的地方才打開（著色器），站點圖示也是那一刻才出現（這裡用同一條公式算）。
	// 掃描線轉滿一圈就全部打開、寫回底圖，之後不再每格做事。
	private static readonly Dictionary<Location, float> fogReach = new Dictionary<Location, float>();
	private static readonly HashSet<Location> fogShown = new HashSet<Location>();
	private static readonly Dictionary<Location, double> fogPop = new Dictionary<Location, double>();   // 剛被掃到的時間：圖示由大縮到正常大小
	private static float[] fogBase, fogTarget; private static Microsoft.Xna.Framework.Graphics.PackedVector.HalfVector4[] fogData;
	private static bool fogOn = true, fogBypass, fogDirty, fogPending, fogReveal; private static int fogSig = -1;
	private static double fogT0; private static float fogFront;
	private const float FogSlope = 17.86f, FogSeen = 21.43f, FogNear = 16.43f, FogTurn = 11.4f;   // 斜率、兩種視野大小（照網頁，單位 W）、掃描線一圈的秒數
	private static string fogKey = "\u0001"; private static readonly HashSet<int> fogKnown = new HashSet<int>(), fogKnownBeen = new HashSet<int>();   // 這張地圖上次已經亮著的站點：重建時直接亮，不重播

	// 這個站點現在畫不畫：迷霧關掉＝全部畫；開著＝聲納掃到了才畫
	internal static bool Vis(Location l) => !fogOn || fogShown.Contains(l);
	// 剛被掃到的站點：圖示和光圈多放大幾倍（2.6 倍縮回 1 倍，0.7 秒）、透明度（淡入）
	internal static float FogPopScale(Location l) { if (!fogPop.TryGetValue(l, out double t0)) { return 0f; } float q = Math.Min(1f, (float)(Timing.TotalTime - t0) / 0.7f), e = 1f - q; if (q >= 1f) { fogPop.Remove(l); } return 1.6f * e * e * e; }
	internal static float FogPopAlpha(Location l) => fogPop.TryGetValue(l, out double t0) ? Math.Min(1f, (float)(Timing.TotalTime - t0) / 0.7f * 4f) : 1f;

	private static void ResetFog()
	{
		int n = SnakeLayout.Grid; fogReach.Clear(); fogShown.Clear(); fogPop.Clear(); fogBase = new float[n * n]; fogTarget = new float[n * n];
		fogData = new Microsoft.Xna.Framework.Graphics.PackedVector.HalfVector4[n * n]; fogSig = -1; fogPending = fogReveal = false; fogDirty = true;
		fogOn = true;   // 遊戲裡不給關迷霧（看得到整張地圖的站點等於作弊）；開關只留在網頁展示版。以前存的 fog=0 不再讀
	}

	private static void FogStamp(float[] arr, Vector2 p, float reach)
	{
		int n = SnakeLayout.Grid; float k = n / layout.Size, ci = p.X * k, cj = p.Y * k, rr = reach * k, inv = 1f / (FogSlope * SonarView.W);
		int i0 = Math.Max(0, (int)MathF.Floor(ci - rr)), i1 = Math.Min(n - 1, (int)MathF.Ceiling(ci + rr)), j0 = Math.Max(0, (int)MathF.Floor(cj - rr)), j1 = Math.Min(n - 1, (int)MathF.Ceiling(cj + rr));
		for (int j = j0; j <= j1; j++)
		{
			for (int i = i0; i <= i1; i++)
			{
				float dx = i + 0.5f - ci, dy = j + 0.5f - cj, v = Math.Min(1f, (reach - MathF.Sqrt(dx * dx + dy * dy) / k) * inv);
				if (v > arr[j * n + i]) { arr[j * n + i] = v; }
			}
		}
	}

	private static void CommitFog()
	{
		Array.Copy(fogTarget, fogBase, fogBase.Length); double now = Timing.TotalTime;
		foreach (Location l in fogReach.Keys) { if (fogShown.Add(l)) { fogPop[l] = now; } }
		fogPending = fogReveal = false; fogDirty = true;
	}

	// 看得到／去過的站點數量有變才跑
	private static void PlanFog(Map m, Location here)
	{
		if (layout == null || fogBase == null) { return; }
		float W = SonarView.W; string key = m.Seed; bool sameMap = key == fogKey; if (!sameMap) { fogKey = key; fogKnown.Clear(); fogKnownBeen.Clear(); }
		if (fogReveal) { CommitFog(); }
		bool anyNew = false;
		fogBypass = true;
		try
		{
			for (int i = 0; i < m.Locations.Count; i++)
			{
				Location l = m.Locations[i]; if (!l.Discovered && m.IsInFogOfWar(l)) { continue; }
				float to = (l.Visited ? FogSeen : FogNear) * W; if (fogReach.TryGetValue(l, out float had) && had >= to) { continue; }
				bool known = !sameMap || (l.Visited ? fogKnownBeen.Contains(i) : fogKnown.Contains(i)); Vector2 p = D(l);
				fogReach[l] = to; FogStamp(fogTarget, p, to);
				if (known) { FogStamp(fogBase, p, to); fogShown.Add(l); }
				else { anyNew = true; if (fogKnown.Contains(i)) { FogStamp(fogBase, p, FogNear * W); fogShown.Add(l); } }   // 以前就看得到、現在變成去過：圖示本來就在，只有視野變大
				fogKnown.Add(i); if (l.Visited) { fogKnownBeen.Add(i); }
			}
		}
		finally { fogBypass = false; }
		if (anyNew) { fogPending = true; }
		fogDirty = true;
	}

	// 這一點被聲納掃到了沒（跟著色器 FogAt 同一條公式）
	private static bool FogSwept(Vector2 p)
	{
		if (!fogReveal || view == null) { return !fogPending; }
		Vector2 v = (p - subPosition) / view.Radius; float turned = (float)((Timing.TotalTime - fogT0) / FogTurn);
		float q = (view.SweepAngle - MathF.Atan2(v.Y, v.X)) / MathHelper.TwoPi; q -= MathF.Floor(q);
		return q < turned || fogFront - Vector2.Distance(p, view.PingOrigin) / view.Radius > 0.03f;
	}
	// 地圖上某一點現在看不看得到（0～1，不含雜訊）：潛艇剩下的航線用
	internal static float FogVisAt(Vector2 p)
	{
		if (!fogOn || fogBase == null || layout == null) { return 1f; }
		int n = SnakeLayout.Grid; float k = n / layout.Size; int i = Math.Clamp((int)(p.X * k), 0, n - 1), j = Math.Clamp((int)(p.Y * k), 0, n - 1);
		float v = fogBase[j * n + i]; if ((fogReveal || fogPending) && fogTarget[j * n + i] > v && FogSwept(p)) { v = fogTarget[j * n + i]; }
		return MathHelper.Clamp((v - 0.36f) / 0.28f, 0f, 1f);
	}

	// 每次畫大地圖前呼叫：只有「正在掃」或「剛切換、剛重算」時才做事
	private static void StepFog()
	{
		if (layout == null || fogBase == null || view == null) { return; }
		double now = Timing.TotalTime;
		if (fogPending && !fogReveal && view.BootAge >= 2.2f)             // 開機演出跑完才開始掃，不然看不到
		{
			fogReveal = true; fogT0 = now; fogFront = 0f; view.PingAge = 0f; view.PingOrigin = subPosition; pingTimer = 9f;
		}
		if (fogReveal)
		{
			float turned = (float)((now - fogT0) / FogTurn); fogFront = Math.Max(fogFront, view.PingAge * 0.42f);
			view.FogTurned = turned; view.FogPing = fogFront;
			foreach (Location l in fogReach.Keys) { if (!fogShown.Contains(l) && FogSwept(D(l))) { fogShown.Add(l); fogPop[l] = now; } }
			if (turned >= 1.02f) { CommitFog(); }
		}
		if (!fogReveal) { view.FogTurned = fogPending ? 0f : 9f; view.FogPing = fogPending ? 0f : 99f; }
		if (fogDirty && radField != null && !radField.IsDisposed)
		{
			float[] prog = layout.Progress;
			for (int i = 0; i < fogData.Length; i++) { fogData[i] = new Microsoft.Xna.Framework.Graphics.PackedVector.HalfVector4(prog[i], fogOn ? fogTarget[i] : 1f, fogOn ? fogBase[i] : 1f, 0f); }
			radField.SetData(fogData); fogDirty = false;
		}
	}

	private static void RenderView(Map m, CampaignMode campaign, Location here, Vector2 sub, Rectangle rect)
	{
		float delta = Math.Min(waiting, 0.1f); waiting = 0f; drawnSinceRender = false;
		if (routeCount != m.Connections.Count)
		{
			routeCount = m.Connections.Count;
			paths.Clear(); var segs = new List<Vector2[]>();
			foreach (LocationConnection c in m.Connections) { Vector2[] pp = PathOf(c); for (int j = 0; j + 4 < pp.Length; j += 4) { segs.Add(new[] { pp[j], pp[Math.Min(pp.Length - 1, j + 4)] }); } }
			view.Routes = segs.ToArray();
			view.ClearTerrain();
		}
		{   // 戰爭迷霧（照網頁）：看得到的站點周圍一圈是亮的；看得到的站點或去過的站點有變才重算
			int shown = 0, been = 0; fogBypass = true;
			try { foreach (Location l in m.Locations) { if (l.Discovered || !m.IsInFogOfWar(l)) { shown++; if (l.Visited) { been++; } } } } finally { fogBypass = false; }
			if (shown * 1000 + been != fogSig) { fogSig = shown * 1000 + been; PlanFog(m, here); }
			StepFog();
		}
		Radiation radiation = m.Radiation;
		view.Radiation = radiation != null && radiation.Enabled;
		if (view.Radiation)
		{
			view.RadiationX = (radiation.Amount - radiation.increasedAmount) / Math.Max(1f, m.Width);   // 原版輻射前緣／地圖寬＝網頁拉桿的 0～100%（桌面照面積排名線性蓋滿）
			Vector3 c = radiation.Params.RadiationBorderTint.ToVector3(); float top = Math.Max(c.X, Math.Max(c.Y, c.Z));
			view.RadiationColor = top < 0.05f ? new Vector3(0.85f, 0.35f, 0.18f) : c / top * 0.85f;
		}
		Location selected = m.SelectedLocation;
		if (!ready) { view.BootAge = 0f; view.PingAge = 99f; pingTimer = 7f; lastSelected = selected; }        // 打開地圖：啟動效果（地形從潛艇往外長出來），聲納等啟動完才打
		// 潛艇高度：在航道關卡時在航道高度；停在前哨站（或還沒出發）時在站點圖示正下方
		bool onRoute = Level.Loaded?.Type == LevelData.LevelType.LocationConnection;
		view.SubHeight = onRoute ? SonarView.Top : SonarView.Top * 0.67f;
		if (!subPlaced) { subPosition = sub; subPlaced = true; }
		subPosition = Vector2.Lerp(subPosition, sub, 1f - MathF.Exp(-delta * 2.5f));
		pingTimer -= delta;
		if (pingTimer <= 0f || selected != lastSelected) { pingTimer = 9f; view.PingAge = 0f; view.PingOrigin = subPosition; }   // 玩家的聲納：定時打一次，選了目的地也打一次
		lastSelected = selected;

		StepCamera(m, rect.Width, rect.Height, delta);
		if (neighboursOf != here || neighbourCount != here.Connections.Count)
		{
			neighboursOf = here; neighbourCount = here.Connections.Count; neighbours.Clear();
			foreach (LocationConnection c in here.Connections) { foreach (Location l in c.Locations) { if (l != here) { neighbours.Add(l); } } }
		}
		shownHere = here;
		Collect(m, campaign, here, selected);
		stations.Clear(); labels.Clear(); bool iconMade = false; EnsureNewsTextures(GameMain.Instance.GraphicsDevice);
		float reach = view.Radius * 1.75f, K = view.PinScale, seeA = float.MaxValue, seeB = float.MinValue;
		foreach (Location l in m.Locations)
		{
			Vector2 lp = D(l); if (Vector2.DistanceSquared(lp, camFocus) > reach * reach) { continue; }
			if (!Vis(l)) { continue; }
			if (!iconMade) { iconMade = EnsureFactionIcon(GameMain.Instance.GraphicsDevice, l.Faction?.Prefab) || EnsureIconEdge(GameMain.Instance.GraphicsDevice, StationSprite(l)); }
			if (m.endLocations.Contains(l) && l != m.endLocations[0]) { continue; }
			bool near = neighbours.Contains(l), cur = l == here; marks.TryGetValue(l, out Mark mk);
			// 顏色照網頁：所在＝淡青白、相鄰＝金、去過＝青綠、沒去過＝橘；有標記的照標記色
			Color color = mk != null ? (mk.Kind == 2 ? mk.Tint : mk.Kind == 3 ? EventColor : AttackColor) : cur ? CurColor : l.Visited ? SeenColor : near ? NearColor : UnseenColor;   // 去過的站就是綠的（就算現在能回去），只是比較亮
			// 任務／事件只在「現在能去的站點」（和所在站、遭襲、滑鼠指到的站、故事任務指派的站）顯示完整字牌，其他是極簡標記
			bool full = mk != null && (mk.Kind == 4 || mk.Story || near || cur || m.HighlightedLocation == l || peek == l);
			stations.Add(new SonarView.Station { Pos = lp, Color = color, Kind = mk?.Kind ?? 0, On = near || cur, Dim = near || cur ? 0.82f : l.Visited ? 0.5f : 0.26f, Minimal = mk != null && !full, Pop = FogPopScale(l), Foot = PostTop(l) });
			if (Vector2.DistanceSquared(lp, camFocus) < view.Radius * view.Radius) { seeA = Math.Min(seeA, l.MapPosition.X); seeB = Math.Max(seeB, l.MapPosition.X); }
			float lit = full ? 1f : mk != null ? NewsAmount(l) : 0f;                  // 新聞演到它、講到它時，極簡標記的字牌也展開
			if (mk != null && lit > 0.01f)
			{
				float bn = view.BornAt(lp), e2 = 1f - (1f - bn) * (1f - bn), zz = 0.35f + 0.65f * e2 + 0.12f * MathF.Sin(MathHelper.Pi * bn);
				labels.Add(new LabelItem { L = l, M = mk, Pos = lp, V = view.EdgeAt(lp) * bn * lit * (1f - gateV), Units = (cur ? 1.5f : 1.25f) * zz * K * NewsPose(l).scale });
			}
		}
		// 船頭照航線方向（照網頁）：選了目的地＝對著那條航線的起步方向；在航道關卡＝對著這條航道；都沒有＝維持上一次的方向
		Vector2 heading = lastHeading;
		{
			Level lv = Level.Loaded;
			if (selected != null && selected != here) { heading = Along(here, selected, 0.05f) - D(here); }
			else if (lv?.Type == LevelData.LevelType.LocationConnection && lv.StartLocation != null && lv.EndLocation != null)
			{
				Location other = here == lv.StartLocation ? lv.EndLocation : lv.StartLocation;
				heading = here == lv.EndLocation ? D(here) - Along(other, here, 0.95f) : Along(here, other, 0.05f) - D(here);
			}
			if (heading.LengthSquared() > 1e-6f) { lastHeading = heading; } else { heading = lastHeading; }
		}
		if (layout != null) { Vector2 fv = layout.ToMap(camFocus); view.HudFocusX = fv.X; if (seeA > seeB) { seeA = seeB = fv.X; } view.HudSeeA = seeA; view.HudSeeB = seeB; }
		view.Render(rect.Width, rect.Height, delta, stations, subPosition, heading, GUI.Scale);
		{   // 播報員干擾（照網頁）：離終點（歐羅巴之眼）越近越強；熱液廢土深處（戰役進度 0.74～0.8 以後）輕微
			Location end = m.endLocations != null && m.endLocations.Count > 0 ? m.endLocations[0] : null; float unit = layout != null ? 2f * layout.R * SonarView.W / 51f : Math.Max(1f, m.Width / 51f);
			float d = end == null ? 999f : Vector2.Distance(subPosition, D(end)) / unit, ey = 1f - MathHelper.Clamp((d - 1.5f) / 8f, 0f, 1f); ey = ey * ey * (3f - 2f * ey);
			float pf = layout != null ? layout.ProgressAt(subPosition) : MathHelper.Clamp(subVanilla.X / Math.Max(1f, m.Width), 0f, 1f), hy = MathHelper.Clamp((pf * 5f - 3.7f) / 0.3f, 0f, 1f) * 0.3f;
			BaReporter.SetJam(Math.Max(hy, ey), d < 2.2f);
		}
		BaReporter.Update(campaign, here, delta, newsRunning);
		SonarView.Reveal = BaReporter.Reveal; SonarView.DialShift = BaReporter.DialShift; SonarView.WithEmblem = BaReporter.HasEmblem || BaReporter.Ready;
		hudTurn = !hudTurn;                                              // 底部介面變化慢，隔一張畫一次就夠；播報員收放時每張都畫
		if (hudTurn || !ready || BaReporter.Changing || view.Hud == null || view.Hud.Width != rect.Width) { view.RenderHud(rect.Width, GUI.IntScale(40f), GUI.Scale, m.Width, subVanilla); }
		ready = true;
	}

	// ───────── 繪製 ─────────
	private static void DrawPrefix(Map __instance, CampaignMode campaign, GUICustomComponent mapContainer)
	{
		drawing = false;
		if (failed || !ready || __instance != map || campaign == null || view?.Texture == null) { return; }
		Rectangle rect = mapContainer.Rect;
		if (rect.Width != view.Width || rect.Height != view.Height) { return; }   // 剛改視窗大小，等下一次更新
		try
		{
			// 官方每次繪製都會加一點點飄移，這裡用同一個公式先算好再抵銷
			double t = Timing.TotalTime;
			Vector2 noise = new Vector2(
				(float)PerlinNoise.CalculatePerlin(t * 0.1f % 255, t * 0.1f % 255, 0) - 0.5f,
				(float)PerlinNoise.CalculatePerlin(t * 0.2f % 255, t * 0.2f % 255, 0.5f) - 0.5f) * 10.0f;
			Swap(__instance, rect, OwnClamp(__instance, __instance.DrawOffset) + noise, lines: true);
			FindNews(__instance); drawing = true;
		}
		catch (Exception e) { Fail(e); }
	}

	private static void DrawFinalizer()
	{
		if (drawing) { drawing = false; drawnSinceRender = true; }
		Restore();
	}

	private static bool ClampPrefix(Map __instance, Vector2 drawOffset, ref Vector2 __result)
	{
		if (!drawing || __instance != map) { return true; }
		__result = OwnClamp(__instance, drawOffset);
		return false;
	}

	private static bool FogPrefix(Map __instance, Location location, ref bool __result)
	{
		if (!swapped || fogBypass || __instance != map) { return true; }
		__result = fogOn && fogged.Contains(location);                     // 迷霧關掉：全部站點都看得到
		return false;
	}

	private static bool BackgroundPrefix(SpriteBatch spriteBatch, Rectangle rect)
	{
		if (!drawing || view?.Texture == null) { return true; }
		Adapt();
		spriteBatch.Draw(view.Texture, rect, Color.White);
		return false;
	}

	// ───────── 底部介面 ─────────
	private static GUIFrame newsFrame; private static Color[] newsColors; private static readonly List<GUIComponent> newsHidden = new List<GUIComponent>();
	private static Texture2D fade; private static Rectangle mapRect; private static bool newsRunning;

	// 方位儀與數據欄：出任何錯都記一行、退回原版畫面，不讓錯誤丟進遊戲的地圖繪製
	private static bool HudPrefix(Map __instance, SpriteBatch spriteBatch, Rectangle rect)
	{
		try { return DrawHud(__instance, spriteBatch, rect); }
		catch (Exception e) { Fail(e); return true; }
	}

	private static bool DrawHud(Map __instance, SpriteBatch spriteBatch, Rectangle rect)
	{
		if (!drawing || view?.Hud == null || view.Hud.IsDisposed || view.Hud.Width != rect.Width) { return true; }
		float ui = GUI.Scale; int ticker = GUI.IntScale(40f); mapRect = rect;
		spriteBatch.End(); spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
		try { DrawPeek(spriteBatch); } catch { }                             // 正在看的遠處的站
		try { DrawSelect(spriteBatch); } catch { }                           // 選取目的地的框：在站點圖示上面、字牌下面
		DrawMarks(spriteBatch, __instance, rect, ui);                       // 字牌、滑鼠航線：畫在底部介面下面（跟網頁一樣）
		// 遊戲預設的混色不是預乘透明度，這張圖是，所以單獨用自己的混色貼
		spriteBatch.End(); spriteBatch.Begin(SpriteSortMode.Deferred, SonarView.blend, GUI.SamplerState, null, GameMain.ScissorTestEnable);
		spriteBatch.Draw(view.Hud, new Rectangle(rect.X, rect.Bottom - view.Hud.Height, rect.Width, view.Hud.Height), Color.White);
		spriteBatch.End(); spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
		BaReporter.Draw(spriteBatch, rect.X + BaReporter.Left * ui, rect.Bottom - ticker, ui);
		Vector2 dial = new Vector2(rect.X, rect.Bottom - view.Hud.Height) + SonarView.DialCenter(ui, view.Hud.Height - ticker);
		Vector2 at = dial + new Vector2(SonarView.DialRadius * 1.52f * ui + 16f * ui, -31f * ui); float step = 22f * ui;   // 數據欄讓出外圈歐羅巴之眼的位置
		Color name = new Color(120, 168, 160) * 0.85f, value = new Color(207, 237, 230) * MathHelper.Lerp(0.75f, 1f, __instance.hudVisibility);
		void Row(string label, string text)
		{
			GUI.DrawString(spriteBatch, at, label, name, font: GUIStyle.SmallFont);
			GUI.DrawString(spriteBatch, at + new Vector2(96f * ui, 0f), text, value, font: GUIStyle.SmallFont);
			at.Y += step;
		}
		// 跟原版同樣的三個數字，只是收在一起、固定小數位
		Row("LAT", (-__instance.DrawOffset.Y / 100f).ToString("00.00", System.Globalization.CultureInfo.InvariantCulture));
		Row("LON", (-__instance.DrawOffset.X / 100f).ToString("00.00", System.Globalization.CultureInfo.InvariantCulture));
		Row("JOVIAN FLUX", (__instance.cameraNoiseStrength * 500f).ToString("000.0", System.Globalization.CultureInfo.InvariantCulture));
		DrawEye(spriteBatch, __instance, dial, SonarView.DialRadius * ui, ui);
		DrawNav(spriteBatch, __instance, dial, SonarView.DialRadius * ui, ui);
		BaReporter.DrawButton(spriteBatch, rect.X + BaReporter.Left * ui, rect.Bottom - ticker * 0.5f, ui);
		BaReporter.DrawTip(spriteBatch, rect.X + BaReporter.Left * ui, rect.Bottom - ticker, ui);
		DrawZone(spriteBatch, __instance, rect, ui);
		return false;
	}

	// ───────── 區域名稱 ─────────
	// 開地圖時所在海域跟上次顯示的不同（含開新存檔第一次開地圖），等啟動效果開始後在上方浮出一次：
	// 兩條細線從中間展開、字一格一格解碼、邊緣柔淡的暗色底襯、海域主色，約 3 秒後淡出。只記在記憶體，不寫存檔。
	private static int zoneShown = -1; private static float zoneAge = -1f; private static string zoneText; private static Color zoneColor; private static double zoneLast;
	private static Texture2D zoneGlow, zoneLine;
	private static readonly Color[] ZoneColors = { new Color(90, 168, 208), new Color(79, 176, 176), new Color(79, 138, 203), new Color(110, 114, 204), new Color(208, 122, 74) };
	private static readonly string[] ScrambleS = { "#", "%", "&", "@", "$", "*", "+", "=" };
	// 開始顯示時算好：字體、縮放、每個字的字串與寬度、總寬，之後每格不再產生字串
	private static GUIFont zoneFont; private static float zoneScale, zoneGap, zoneW, zoneH; private static string[] zoneChars, zoneScr; private static float[] zoneCw;
	private static readonly Random zoneRnd = new Random(); private static readonly Vector2[] zoneOff = { new Vector2(-1.5f, 0f), new Vector2(1.5f, 0f), new Vector2(0f, -1.5f), new Vector2(0f, 1.5f) };
	private static int zoneTick = -1;
	private static void DrawZone(SpriteBatch sb, Map m, Rectangle rect, float ui)
	{
		double now = Timing.TotalTime; float dt = (float)Math.Clamp(now - zoneLast, 0.0, 0.1); zoneLast = now;
		Location here = m.CurrentLocation;
		if (zoneAge < 0f)
		{
			if (here?.Biome == null || view == null || view.BootAge < 1.6f) { return; }
			int z = Math.Clamp((int)MathF.Round(IndexOf(here.Biome)), 0, 4); if (z == zoneShown) { return; }
			zoneShown = z; zoneAge = 0f; zoneText = here.Biome.DisplayName.Value ?? ""; zoneColor = ZoneColors[z];
			string lang0 = GameSettings.CurrentConfig.Language.Value.ToString().ToLowerInvariant();
			bool cjk0 = lang0.Contains("chinese") || lang0.Contains("japanese") || lang0.Contains("korean");
			zoneFont = cjk0 ? GUIStyle.LargeFont : GUIStyle.MonospacedFont; string tx = cjk0 ? zoneText : zoneText.ToUpperInvariant();
			float px0 = (cjk0 ? 34f : 38f) * ui; zoneScale = zoneFont.Size > 0 ? px0 / zoneFont.Size : 1f; zoneGap = (cjk0 ? 0.2f : 0.35f) * px0;
			zoneChars = new string[tx.Length]; zoneCw = new float[tx.Length]; zoneScr = new string[tx.Length]; zoneW = -zoneGap;
			for (int i = 0; i < tx.Length; i++) { zoneChars[i] = tx[i].ToString(); zoneCw[i] = zoneFont.MeasureString(zoneChars[i]).X * zoneScale; zoneW += zoneCw[i] + zoneGap; }
			zoneH = zoneFont.MeasureString("M").Y * zoneScale; zoneTick = -1;
		}
		zoneAge += dt; float t = zoneAge; if (t > 4.7f) { zoneAge = -1f; return; }
		if (zoneGlow == null || zoneGlow.IsDisposed)
		{
			var g = new Color[64 * 32];
			for (int gy = 0; gy < 32; gy++) { for (int gx = 0; gx < 64; gx++) { float dx = (gx + 0.5f - 32f) / 32f, dy = (gy + 0.5f - 16f) / 16f, d = MathF.Sqrt(dx * dx + dy * dy);
				float a = d < 0.45f ? MathHelper.Lerp(0.78f, 0.62f, d / 0.45f) : d < 0.75f ? MathHelper.Lerp(0.62f, 0.28f, (d - 0.45f) / 0.3f) : d < 1f ? MathHelper.Lerp(0.28f, 0f, (d - 0.75f) / 0.25f) : 0f;
				g[gy * 64 + gx] = new Color(2, 8, 10) * a; } }
			zoneGlow = new Texture2D(sb.GraphicsDevice, 64, 32); zoneGlow.SetData(g);
			var l = new Color[64]; for (int gx = 0; gx < 64; gx++) { l[gx] = Color.White * (1f - Math.Abs(gx + 0.5f - 32f) / 32f); }
			zoneLine = new Texture2D(sb.GraphicsDevice, 64, 1); zoneLine.SetData(l);
		}
		float fade = t < 3.9f ? Math.Min(1f, t / 0.2f) : Math.Max(0f, 1f - (t - 3.9f) / 0.8f), grow = Math.Min(1f, t / 0.45f), dec = MathHelper.Clamp((t - 0.3f) / 0.9f, 0f, 1f);
		float w = zoneW, h = zoneH, cx = rect.Center.X, top = rect.Y + rect.Height * 0.15f, lineW = Math.Max(240f * ui, w + 100f * ui);
		sb.Draw(zoneGlow, new Rectangle((int)(cx - (w + 180f * ui) * 0.5f), (int)(top - 26f * ui), (int)(w + 180f * ui), (int)(h + 70f * ui)), Color.White * fade);
		float y1 = top, y2 = top + 9f * ui + h + 9f * ui, lw = lineW * grow;
		sb.Draw(zoneLine, new Rectangle((int)(cx - lw * 0.5f), (int)y1, (int)lw, Math.Max(1, (int)ui)), zoneColor * fade);
		sb.Draw(zoneLine, new Rectangle((int)(cx - lw * 0.5f), (int)y2, (int)lw, Math.Max(1, (int)ui)), zoneColor * fade);
		int n = (int)(dec * zoneChars.Length), tick = (int)(t * 30f); float x = cx - w * 0.5f, ty = y1 + 9f * ui;
		if (tick != zoneTick) { zoneTick = tick; for (int i = 0; i < zoneScr.Length; i++) { zoneScr[i] = zoneChars[i] == " " ? " " : ScrambleS[zoneRnd.Next(ScrambleS.Length)]; } }   // 亂碼每秒換 30 次，不是每格
		Color glow = zoneColor * (0.22f * fade), main = Color.Lerp(zoneColor, Color.White, 0.25f) * fade;
		for (int i = 0; i < zoneChars.Length; i++)
		{
			string shown = i < n || zoneChars[i] == " " ? zoneChars[i] : i < n + 3 ? zoneScr[i] : null;
			if (shown != null)
			{
				foreach (Vector2 o in zoneOff) { zoneFont.DrawString(sb, shown, new Vector2(x, ty) + o * ui, glow, 0f, Vector2.Zero, zoneScale, SpriteEffects.None, 0f); }
				zoneFont.DrawString(sb, shown, new Vector2(x, ty), main, 0f, Vector2.Zero, zoneScale, SpriteEffects.None, 0f);
			}
			x += zoneCw[i] + zoneGap;
		}
	}

	// 方位儀外圈的歐羅巴之眼：用原版終點站圖示，指向終點在畫面上的方向，開口（下方兩腳之間）朝方位儀中心；到了終點就不畫
	private static Texture2D eyeIcon; private static bool eyeFailed; private static float eyeAngle = float.NaN;
	// 金色箭頭：往終點的大方向。不是指定某一個下一站：把「沿最短路線往前三站、所有一樣近的走法」會到的站點取平均位置，指向那裡；
	// 左右兩條路一樣近時箭頭指中間。到終點的站數整張地圖只算一次，所在站點換了才重算目標
	private static Location navFor; private static Map navMap; private static Vector2? navGoal; private static readonly Dictionary<Location, int> navDist = new Dictionary<Location, int>();
	private static void DrawNav(SpriteBatch sb, Map m, Vector2 dial, float r, float ui)
	{
		Location here = shownHere, end = m.endLocations != null && m.endLocations.Count > 0 ? m.endLocations[0] : null;
		if (here == null || end == null || view == null) { return; }
		if (navMap != m || navDist.Count == 0)
		{
			navMap = m; navFor = null; navDist.Clear(); navDist[end] = 0; var queue = new Queue<Location>(); queue.Enqueue(end);
			while (queue.Count > 0)
			{
				Location x = queue.Dequeue();
				foreach (LocationConnection c in x.Connections) { Location y = c.OtherLocation(x); if (y != null && !navDist.ContainsKey(y)) { navDist[y] = navDist[x] + 1; queue.Enqueue(y); } }
			}
		}
		if (navFor != here)
		{
			navFor = here; navGoal = null;
			var front = new List<Location> { here }; var fronts = new List<List<Location>>();
			for (int k = 0; k < 3; k++)
			{
				var next = new HashSet<Location>();
				foreach (Location x in front) { if (!navDist.TryGetValue(x, out int dx)) { continue; } foreach (LocationConnection c in x.Connections) { Location y = c.OtherLocation(x); if (y != null && navDist.TryGetValue(y, out int dy) && dy == dx - 1) { next.Add(y); } } }
				if (next.Count == 0) { break; }
				front = new List<Location>(next); fronts.Add(front);
			}
			// 大方向不能指錯（照網頁 NAVG）：先用前三站的平均；跟任何一個真正的下一站差超過 45°（死角：要先往回走再繞過去）就改用前兩站、再不行用下一站；
			// 兩條一樣近又分很開時指比較接近大方向的那一站
			if (fronts.Count > 0)
			{
				Vector2 o = D(here); List<Location> nx = fronts[0];
				Vector2 Avg(List<Location> f) { Vector2 sum = Vector2.Zero; foreach (Location x in f) { sum += D(x); } return sum / f.Count; }
				float Ang(Vector2 p) => MathF.Atan2(p.Y - o.Y, p.X - o.X);
				float Off(Vector2 g) { float a = Ang(g), best = 9f; foreach (Location y in nx) { best = Math.Min(best, MathF.Abs(MathHelper.WrapAngle(a - Ang(D(y))))); } return best; }
				for (int k = fronts.Count - 1; k >= 0 && navGoal == null; k--) { Vector2 g = Avg(fronts[k]); if (Off(g) <= MathHelper.PiOver4) { navGoal = g; } }
				if (navGoal == null)
				{
					float a3 = Ang(Avg(fronts[fronts.Count - 1])); Location b = nx[0];
					foreach (Location y in nx) { if (MathF.Abs(MathHelper.WrapAngle(Ang(D(y)) - a3)) < MathF.Abs(MathHelper.WrapAngle(Ang(D(b)) - a3))) { b = y; } }
					navGoal = D(b);
				}
			}
		}
		if (navGoal == null) { return; }
		Vector2 d = navGoal.Value - D(here); float len = d.Length(); if (len < 1f) { return; }
		Vector2 v = view.Project(view.Focus + d / len * view.Radius * 0.2f, 0f) - view.Project(view.Focus, 0f);
		if (v.LengthSquared() < 1e-4f) { return; }
		float aa = MathF.Atan2(v.Y, v.X); bool near = !float.IsNaN(eyeAngle) && MathF.Abs(MathHelper.WrapAngle(aa - eyeAngle)) < 0.6f;   // 跟歐羅巴之眼同方向時畫在圈內，不疊在一起
		float r1 = near ? r * 0.97f : r * 1.22f, r0 = near ? r * 0.80f : r * 1.06f, w0 = near ? 0.14f : 0.10f; Color gold = new Color(232, 204, 140);
		Vector2 At(float a, float dd) => dial + new Vector2(MathF.Cos(a), MathF.Sin(a)) * dd;
		Vector2 t1 = At(aa, r1), t2 = At(aa - w0, r0), t3 = At(aa + w0, r0);
		for (int i = 1; i < 6; i++) { GUI.DrawLine(sb, t1, Vector2.Lerp(t2, t3, i / 6f), gold * 0.28f, 0f, Math.Max(1f, 1.6f * ui)); }
		float lw = Math.Max(1f, 1.6f * ui); GUI.DrawLine(sb, t1, t2, gold * 0.95f, 0f, lw); GUI.DrawLine(sb, t1, t3, gold * 0.95f, 0f, lw); GUI.DrawLine(sb, t2, t3, gold * 0.95f, 0f, lw);
	}
	private static void DrawEye(SpriteBatch sb, Map m, Vector2 dial, float r, float ui)
	{
		eyeAngle = float.NaN;
		Location end = m.endLocations != null && m.endLocations.Count > 0 ? m.endLocations[0] : null; Sprite s = end?.Type?.Sprite;
		if (eyeFailed || end == null || s?.Texture == null || view == null) { return; }
		Vector2 d = D(end) - subPosition; float len = d.Length(); if (len < 30f) { return; }
		Vector2 v = view.Project(view.Focus + d / len * view.Radius * 0.2f, 0f) - view.Project(view.Focus, 0f);   // 在畫面中心算方向：潛艇在畫面外或鏡頭後方時也算得出來
		if (v.LengthSquared() < 1e-4f) { return; }
		if (eyeIcon == null || eyeIcon.IsDisposed)
		{
			try { eyeIcon = TintEye(sb.GraphicsDevice, s); }
			catch (Exception e) { eyeFailed = true; BaLog.LogError("歐羅巴之眼不畫，地圖照常：" + e.Message); return; }      // 出錯只少一個眼睛，不影響地圖
		}
		float na = MathF.Atan2(v.Y, v.X), R = r * 1.21f, sz = r * 0.532f; eyeAngle = na; var dir = new Vector2(MathF.Cos(na), MathF.Sin(na));
		GUI.DrawLine(sb, dial + dir * r * 0.99f, dial + dir * (R - sz * 0.52f), new Color(127, 181, 172) * 0.9f, 0f, Math.Max(1f, 2f * ui));
		sb.Draw(eyeIcon, dial + dir * R, null, Color.White, na + MathHelper.PiOver2, new Vector2(eyeIcon.Width, eyeIcon.Height) * 0.5f, sz / eyeIcon.Width, SpriteEffects.None, 0f);
	}

	// 原圖自帶黑色陰影：偏暗的地方變透明，只留亮的圖案，再染成去過站點的顏色（跟方位儀同色系、不發光）
	private static Texture2D TintEye(GraphicsDevice device, Sprite s)
	{
		Rectangle src = s.SourceRect; Color[] d = ReadSprite(device, s);
		var tint = new Vector3(147f, 200f, 191f) / 255f;
		for (int i = 0; i < d.Length; i++)
		{
			Color c = d[i]; float l = (c.R + c.G + c.B) / 3f, k = MathHelper.Clamp((l - 25f) / 70f, 0f, 1f); k = k * k * (3f - 2f * k);
			float a = c.A / 255f * k; Vector3 rgb = new Vector3(c.R, c.G, c.B) / 255f * tint;
			d[i] = new Color(rgb.X * a, rgb.Y * a, rgb.Z * a, a);
		}
		var t = new Texture2D(device, src.Width, src.Height); t.SetData(d); return t;
	}

	private static void ShowOriginalNews()
	{
		if (newsFrame != null && newsColors != null)
		{
			newsFrame.Color = newsColors[0]; newsFrame.HoverColor = newsColors[1]; newsFrame.SelectedColor = newsColors[2]; newsFrame.PressedColor = newsColors[3];
			foreach (GUIComponent c in newsHidden) { c.Visible = true; }
		}
		newsFrame = null; newsColors = null; newsHidden.Clear();
	}

	private static bool NewsPrefix(Map __instance, SpriteBatch spriteBatch, GUICustomComponent container)
	{
		if (failed || !ready || __instance != map || mapRect.Width == 0 || view?.Hud == null) { ShowOriginalNews(); return true; }
		try
		{
			if (container.Parent is GUIFrame frame && frame != newsFrame)
			{
				// 原版的條紋底和灰色標題先藏起來（不刪，要變回原版時還原）
				ShowOriginalNews(); newsFrame = frame; newsColors = new[] { frame.Color, frame.HoverColor, frame.SelectedColor, frame.PressedColor };
				frame.Color = frame.HoverColor = frame.SelectedColor = frame.PressedColor = Color.Transparent;
				foreach (GUIComponent c in frame.Children) { if (c is GUIImage && c.Visible) { newsHidden.Add(c); c.Visible = false; } }
			}
			float ui = GUI.Scale; Rectangle rect = container.Rect; float middle = rect.Center.Y;
			string title = newsTitle ??= BaLeaveButton.Caps(GUIStyle.SubHeadingFont, TextManager.Get("breakingnews").Value);   /* 先轉成畫出來的大小寫再量寬度（英文會自動變大寫） */ const float titleScale = 0.99f, textScale = 0.95f;
			Vector2 size = GUIStyle.SubHeadingFont.MeasureString(title) * titleScale; float x = mapRect.X + 46f * ui, shift = 0f;
			if (BaReporter.Ready) { shift = (BaReporter.Button + 6f) * ui; x = mapRect.X + BaReporter.Left * ui + shift; }
			if (BaReporter.HasEmblem && BaReporter.Faction?.Prefab is FactionPrefab side && (side.IconSmall ?? side.Icon) is Sprite emblem)      // 哪一派的新聞
			{
				var ep = new Vector2(mapRect.X + 38f * ui + shift, middle); var er = new Rectangle((int)(ep.X - 15f * ui), (int)(ep.Y - 15f * ui), (int)(30f * ui), (int)(30f * ui));
				for (int pass = 0; pass < BaReporter.JamPasses; pass++)        // 干擾時切條錯位、紅青色偏（照網頁）
				{
					BaReporter.JamPass(spriteBatch, 1, er, pass, out Vector2 off, out Color tint, out bool sh);
					emblem.Draw(spriteBatch, ep + off, sh ? tint : side.IconColor, emblem.size * 0.5f, 0f, 30f * ui / Math.Max(emblem.size.X, emblem.size.Y));
				}
				BaReporter.JamEnd(spriteBatch); x = mapRect.X + 62f * ui + shift;
			}
			var tr = new Rectangle((int)x, (int)(middle - size.Y * 0.5f), (int)size.X, (int)size.Y);
			for (int pass = 0; pass < BaReporter.JamPasses; pass++)
			{
				BaReporter.JamPass(spriteBatch, 0, tr, pass, out Vector2 off, out Color tint, out bool sh);
				GUIStyle.SubHeadingFont.DrawString(spriteBatch, title, new Vector2(x, middle - size.Y * 0.5f) + off, sh ? tint : new Color(222, 204, 160), 0f, Vector2.Zero, titleScale, SpriteEffects.None, 0f);
			}
			BaReporter.JamEnd(spriteBatch);
			int left = (int)(x + size.X + 18f * ui), soft = (int)(130f * ui); var area = new Rectangle(left, rect.Y, Math.Max(rect.Right - left, 1), rect.Height);

			GraphicsDevice device = spriteBatch.GraphicsDevice; Rectangle old = device.ScissorRectangle;
			spriteBatch.End(); device.ScissorRectangle = Rectangle.Intersect(old, area);
			spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
			bool running = false;
			foreach (var n in __instance.mapNotifications)
			{
				var pos = new Vector2(rect.Right + n.Offset, rect.Center.Y - n.TextSize.Y * 0.5f); int margin = rect.Width / 5;
				n.IsCurrentlyVisible = pos.X < rect.Right - margin && pos.X + n.TextSize.X > rect.X + margin;      // 站點閃爍提示靠這個判斷，照官方算
				if (pos.X > area.Right || pos.X + n.TextSize.X < area.X) { continue; }
				running = true;
				if (BaReporter.Jam > 0.01f) { JammedTicker(spriteBatch, n.Font, n.Text.SanitizedValue, new Vector2(pos.X, middle - n.TextSize.Y * textScale * 0.5f), textScale); }
				else { n.Font.DrawStringWithColors(spriteBatch, n.Text.SanitizedValue, new Vector2(pos.X, middle - n.TextSize.Y * textScale * 0.5f), new Color(196, 220, 214), 0f, Vector2.Zero, textScale, SpriteEffects.None, 0f, n.Text.RichTextData); }
			}
			newsRunning = running;
			if (fade == null || fade.IsDisposed)
			{
				fade = new Texture2D(device, 64, 1); var d = new Color[64];
				for (int i = 0; i < 64; i++) { float a = 1f - i / 63f; a = a * a * (3f - 2f * a); d[i] = new Color(1f, 1f, 1f, a); }
				fade.SetData(d);
			}
			Color dark = new Color(1, 6, 9);
			spriteBatch.Draw(fade, new Rectangle(area.X, area.Y, soft, area.Height), dark);
			spriteBatch.Draw(fade, new Rectangle(area.Right - soft, area.Y, soft, area.Height), null, dark, 0f, Vector2.Zero, SpriteEffects.FlipHorizontally, 0f);
			spriteBatch.End(); device.ScissorRectangle = old;
			spriteBatch.Begin(SpriteSortMode.Deferred, samplerState: GUI.SamplerState, rasterizerState: GameMain.ScissorTestEnable);
			return false;
		}
		catch (Exception e) { Fail(e); return true; }
	}

	// 干擾中的跑馬燈（照網頁）：整行一點紅青色偏；字切成 2～7 個字一段，各自計時錯位、色偏、偶爾變暗
	private static readonly Dictionary<string, (string[] parts, float[] xs)> tickerParts = new Dictionary<string, (string[], float[])>();
	private static void JammedTicker(SpriteBatch sb, GUIFont font, string text, Vector2 at, float scale)
	{
		if (!tickerParts.TryGetValue(text, out var tp))
		{
			if (tickerParts.Count > 64) { tickerParts.Clear(); }
			var rnd = new Random(text.GetHashCode()); var parts = new List<string>(); var xs = new List<float>();
			for (int i = 0; i < text.Length;) { int l = Math.Min(text.Length - i, 2 + rnd.Next(6)); xs.Add(font.MeasureString(text.Substring(0, i)).X); parts.Add(text.Substring(i, l)); i += l; }
			tp = (parts.ToArray(), xs.ToArray()); tickerParts[text] = tp;
		}
		float J = BaReporter.Jam, ob = 0.6f + 3.5f * J * J, oa = 0.5f + 0.3f * J; var main = new Color(196, 220, 214); int seed = text.Length * 7;
		font.DrawString(sb, text, at + new Vector2(ob, 0f), new Color(255, 30, 90) * oa, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
		font.DrawString(sb, text, at - new Vector2(ob, 0f), new Color(0, 220, 255) * oa, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
		for (int j = 0; j < tp.parts.Length; j++)
		{
			var (off, o, dim) = BaReporter.ChunkJam(seed + j); Vector2 p = at + new Vector2(tp.xs[j] * scale, 0f) + off;
			if (o > 0f) { font.DrawString(sb, tp.parts[j], p + new Vector2(o, 0f), new Color(255, 30, 90) * 0.9f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f); font.DrawString(sb, tp.parts[j], p - new Vector2(o, 0f), new Color(0, 220, 255) * 0.9f, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f); }
			font.DrawString(sb, tp.parts[j], p, main * dim, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
		}
	}

	private static bool RadiationPrefix(Radiation __instance, Rectangle container)
	{
		if (!drawing || map == null || __instance != map.Radiation) { return true; }
		__instance.radiationMultiplier = null;                     // 輻射區改畫在 3D 檯面上；滑鼠提示的算法照官方
		if (__instance.Enabled && container.Contains(PlayerInput.MousePosition))
		{
			Vector2 under = view.Unproject(PlayerInput.MousePosition - container.Location.ToVector2()); float inside = __instance.Amount - __instance.increasedAmount - (layout != null ? layout.ToMap(under).X : under.X);
			if (inside >= 0f) { __instance.radiationMultiplier = Math.Min(4, (int)(inside / __instance.Params.RadiationEffectMultipliedPerPixelDistance) + 1); }
		}
		return false;
	}
}
