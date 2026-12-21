using System;
using System.IO;
using Barotrauma;
using Barotrauma.Plugins;

namespace Ba.MainMenu
{
    internal static class BaLog
    {
        // 遊戲語言不是中文時，把印在 F3 的訊息換成英文，國外玩家回報問題時看得懂、貼得出來。
        // 訊息的中文原文寫在大地圖的幾個檔案裡（跟作者的另一個模組共用），這裡只做對照替換，那些檔案不用動。
        private static readonly (string Zh, string En)[] Words =
        {
            ("大地圖沒有換：已啟用的模組會自己換大地圖：", "Campaign map not replaced, because this enabled mod replaces it itself: "),
            ("大地圖：找不到著色器，維持原版", "Shader file not found, using the vanilla map"),
            ("大地圖：已載入", "Loaded"),
            ("大地圖沒有啟用，維持原版：", "Not enabled, using the vanilla map: "),
            ("大地圖出錯，已變回原版（開著大地圖按切換鍵可以再試一次，預設 F8）：", "Map error, switched back to the vanilla map (press the toggle key with the map open to try again, F8 by default): "),
            ("大地圖：已切到原版，切回的鍵：", "Switched to the vanilla map. Key to switch back: "),
            ("快捷鍵設定沒有掛上（照預設鍵 F7、F8）：", "Hotkey settings could not be registered (using the default keys F7 and F8): "),
            ("快捷鍵沒有存到檔案（這次遊戲仍然有效）：", "Hotkeys could not be saved to file (still in effect for this session): "),
            ("大地圖：已切回立體聲納地圖", "Switched back to the 3D sonar map"),
            ("官方更新後少了用到的零件", "A game method this mod needs is missing after a game update"),
            ("官方大地圖圖示的寫法變了", "The game's map icon code has changed"),
            ("官方大地圖的寫法變了", "The game's campaign map code has changed"),
            ("站點標記維持原版圖示：", "Location markers stay vanilla: "),
            ("離開按鈕維持原版：", "Leave button stays vanilla: "),
            ("準備確認維持原版：", "Ready check stays vanilla: "),
            ("大地圖圖示出錯（照原版畫這個圖示）：", "Map icon error (this icon is drawn the vanilla way): "),
            ("六角框淡出掛不上（照原版畫）：", "Selection frame fade could not be attached (drawn the vanilla way): "),
            ("桌面外的站點掛不上（桌外可能留有圖示）：", "Could not hide stations outside the table (icons may remain outside it): "),
            ("畫面外箭頭掛不上（照原版畫）：", "Off-screen arrows could not be hidden (drawn the vanilla way): "),
            ("歐羅巴之眼不畫，地圖照常：", "Eye of Europa icon skipped, the map still works: "),
            ("（", " ("), ("）：", "): "), ("）", ")"), ("：", ": "),
        };
        private static string Tr(string text)
        {
            string lang; try { lang = GameSettings.CurrentConfig.Language.Value.ToString(); } catch { lang = ""; }
            if (lang.Contains("Chinese")) { return text; }
            foreach (var (zh, en) in Words) { text = text.Replace(zh, en); }
            return text;
        }
        internal static void LogError(string text) => DebugConsole.NewMessage("[3D Sonar World Map] " + Tr(text), Microsoft.Xna.Framework.Color.Orange);
        internal static void Note(string text) => DebugConsole.NewMessage("[3D Sonar World Map] " + Tr(text), new Microsoft.Xna.Framework.Color(154, 216, 204));
    }
}

namespace SonarMap3D
{
    // 用遊戲內建的外掛方式載入（PluginInfo.xml），不需要其他模組。只改自己畫面上的戰役大地圖，不動存檔。
    public sealed class SonarMap3DPlugin : IBarotraumaPlugin
    {
        public void Init() { }

        public void OnContentLoaded()
        {
            try
            {
                foreach (ContentPackage p in ContentPackageManager.EnabledPackages.All)
                {
                    // 已經有別的模組換掉大地圖時讓它來：SET，或本身就帶同一套大地圖的另一個模組包
                    if (p.Name.StartsWith("SET燃烬") || File.Exists(Path.Combine(p.Dir, "UI", "SonarMap", "sonar.mgfxo"))) { Ba.MainMenu.BaLog.Note("大地圖沒有換：已啟用的模組會自己換大地圖：" + p.Name); return; }
                }
                Ba.SonarMap.BaSonarMap.Install();
            }
            catch (Exception e)
            {
                Ba.MainMenu.BaLog.LogError("Not started: " + e);
                Dispose();
            }
        }

        public void Dispose() => Ba.SonarMap.BaSonarMap.Uninstall();
    }
}
