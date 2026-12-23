using System.IO;

namespace Ba.SonarMap;

// 立體聲納世界地圖 的設定。另一個模組包有自己的一份，其餘 BaSonarMap、BaSonarView、BaReporter 兩邊完全相同
internal static class BaMapSettings
{
	internal const string HarmonyId = "sonarmap3d";
	internal static readonly string Shader = Path.Combine("Shaders", System.OperatingSystem.IsWindows() ? "sonarmap3d.mgfxo" : "sonarmap3d_gl.mgfxo");   // Windows 版遊戲走 DirectX、Linux 版走 OpenGL，著色器各一份（同一份 sonar.hlsl 轉出來）     // 播報員的圖 reporters.png 放在同一個資料夾
	internal const string SaveFile = "SonarMap3D.txt";                                        // 記住播報員開關，存在遊戲的 ModConfigs
	// 開著大地圖時的兩個熱鍵（預設值；玩家可以在「設定 → 模組設定」改，見 BaHotkeys）。官方預設按鍵沒用到 F7、F8
	internal const Microsoft.Xna.Framework.Input.Keys HomeKey = Microsoft.Xna.Framework.Input.Keys.Space;  // 回到自己的潛艇（12-22：F7 看整張戰役拿掉，滾輪滾到底就是整張戰役；開著大地圖時原版會停用角色操作，空白鍵不會讓角色癱倒）
	internal const Microsoft.Xna.Framework.Input.Keys ToggleKey = Microsoft.Xna.Framework.Input.Keys.F8;   // 原版大地圖／立體聲納地圖互換
	internal const bool ReporterOn = false;                                                   // 第一次使用時播報員是開是關
}
