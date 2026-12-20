using System.IO;

namespace Ba.SonarMap;

// 立體聲納世界地圖 的設定。另一個模組包有自己的一份，其餘 BaSonarMap、BaSonarView、BaReporter 兩邊完全相同
internal static class BaMapSettings
{
	internal const string HarmonyId = "sonarmap3d";
	internal static readonly string Shader = Path.Combine("Shaders", "sonarmap3d.mgfxo");     // 播報員的圖 reporters.png 放在同一個資料夾
	internal const string SaveFile = "SonarMap3D.txt";                                        // 記住播報員開關，存在遊戲的 ModConfigs
	internal const bool ReporterOn = false;                                                   // 第一次使用時播報員是開是關
}
