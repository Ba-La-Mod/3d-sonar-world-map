using System;
using System.Linq;
using System.Xml.Linq;
using Ba.MainMenu;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;

namespace Ba.SonarMap;

// 大地圖的兩個熱鍵，玩家可以在遊戲的「設定 → 模組設定」裡自己改。
// 走官方給外掛用的設定管道（ISettingsService）：官方負責顯示、套用、存檔、重設；不同步到伺服器（只是自己鍵盤上的鍵）。
// 官方現成的項目只有開關、數字、文字，沒有「按鍵」，所以這裡自己寫一個：點一下按鈕、再按想要的鍵，Esc 取消。
// 掛不上（官方改了寫法等）就照預設鍵，大地圖照常。
internal static class BaHotkeys
{
	private static KeySetting over, vanilla;

	internal static Keys Over => over != null ? (Keys)over.Value : BaMapSettings.OverKey;          // 看整張戰役
	internal static Keys Vanilla => vanilla != null ? (Keys)vanilla.Value : BaMapSettings.ToggleKey;   // 原版大地圖／立體聲納地圖互換

	// 這一刻有沒有按下：正在打字、設定選單開著（可能正在設定這個鍵）時不算
	internal static bool Hit(Keys key) => key != Keys.None && !GUI.SettingsMenuOpen && GUI.KeyboardDispatcher.Subscriber == null && PlayerInput.KeyHit(key);

	internal static void Register()
	{
		try
		{
			ISettingsService service = PluginServiceProvider.GetService<ISettingsService>();
			over = Add(service, "sonarmap3d.key.overview", BaMapSettings.OverKey, Text("大地圖：看整張戰役", "大地图：查看整个战役", "Campaign map: whole campaign", "Карта кампании: вся кампания"));
			vanilla = Add(service, "sonarmap3d.key.vanilla", BaMapSettings.ToggleKey, Text("大地圖：原版／立體聲納互換", "大地图：原版／立体声纳互换", "Campaign map: vanilla / 3D sonar", "Карта кампании: обычная / 3D-сонар"));
			service.Load();
		}
		catch (Exception e)
		{
			over = vanilla = null;
			BaLog.LogError("快捷鍵設定沒有掛上（照預設鍵 F7、F8）：" + e.Message);
		}
	}

	internal static void Forget() { over = vanilla = null; }

	private static KeySetting Add(ISettingsService service, string id, Keys def, string label)
	{
		Identifier ident = id.ToIdentifier();
		if (service.RegisteredSettings.FirstOrDefault(s => s.Identifier == ident) is KeySetting had) { return had; }   // 重新載入內容時不重複登記
		var made = new KeySetting(ident, def, label, service);
		service.RegisterSetting(made);
		return made;
	}

	private static string Text(string tc, string sc, string en, string ru)
	{
		string lang; try { lang = GameSettings.CurrentConfig.Language.Value.ToString(); } catch { lang = ""; }
		return lang.Contains("Traditional") ? tc : lang.Contains("Chinese") ? sc : lang.Contains("Russian") ? ru : en;
	}

	private sealed class KeySetting : BaseSetting<int>
	{
		private readonly string label; private readonly ISettingsService service;
		private GUIButton button; private bool capturing, clickedThisFrame;

		internal KeySetting(Identifier identifier, Keys def, string label, ISettingsService service) : base(identifier, (int)def)
		{
			this.label = label; this.service = service; SyncMode = SettingSyncMode.NoSync; ShowInUI = true;
		}

		public override void Load(XElement element)
		{
			string text = element.Attribute("value")?.Value;
			Value = text != null && Enum.TryParse(text, out Keys k) && Enum.IsDefined(typeof(Keys), k) ? (int)k : DefaultValue;
		}

		public override void Save(XElement element) { element.SetAttributeValue("value", ((Keys)Value).ToString()); }

		// 官方只在單人或主選單時幫忙存檔；在別人的房間裡改鍵也要記得住，所以套用時自己存一次
		public override void Apply()
		{
			bool changed = HasPendingChanges;
			base.Apply(); IsDirty = false;
			if (changed) { try { service.Save(); } catch (Exception e) { BaLog.LogError("快捷鍵沒有存到檔案（這次遊戲仍然有效）：" + e.Message); } }
		}

		public override void Revert() { base.Revert(); capturing = false; }
		public override void ResetToDefault() { base.ResetToDefault(); capturing = false; }

		private static LocalizedString Name(int key)
		{
			try { KeyOrMouse k = (Keys)key; return k.Name; } catch { return ((Keys)key).ToString(); }
		}

		public override void CreateUI()
		{
			MainUI = new GUIFrame(new RectTransform(new Vector2(1f, 0.07f), null), null);
			LocalizedString text = label; RichString rich = text;
			new GUITextBlock(new RectTransform(new Vector2(0.6f, 1f), MainUI.RectTransform), rich);
			button = new GUIButton(new RectTransform(new Vector2(0.4f, 1f), MainUI.RectTransform, Anchor.TopRight, Pivot.TopRight), Name(PendingValue), Alignment.Center, "GUITextBoxNoIcon")
			{
				OnClicked = (btn, obj) =>
				{
					if (!CanClientEdit) { return false; }
					capturing = !capturing; clickedThisFrame = true; btn.Selected = capturing;
					return true;
				}
			};
			button.OnAddedToGUIUpdateList = c =>
			{
				if (!capturing) { button.Selected = false; button.Text = Name(PendingValue); }   // 重設、取消之後顯示回目前的鍵
			};
			// 等玩家按鍵（照官方「控制」分頁的寫法）：Esc 取消；只收鍵盤的鍵
			new GUICustomComponent(new RectTransform(Vector2.Zero, MainUI.RectTransform), null, (delta, c) =>
			{
				if (!capturing) { return; }
				if (clickedThisFrame) { clickedThisFrame = false; return; }
				Keys[] pressed = PlayerInput.GetKeyboardState.GetPressedKeys();
				if (pressed != null && pressed.Length > 0)
				{
					if (Array.IndexOf(pressed, Keys.Escape) < 0) { PendingValue = (int)pressed[0]; }
					capturing = false; button.Selected = false; button.Text = Name(PendingValue);
				}
				else if (PlayerInput.PrimaryMouseButtonClicked() && GUI.MouseOn != button) { capturing = false; button.Selected = false; }   // 點別的地方＝取消
			});
		}
	}
}
