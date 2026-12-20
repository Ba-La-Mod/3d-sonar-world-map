[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyCompany("Ba-La")]
[assembly: System.Reflection.AssemblyMetadata("GameVersion", "1.15.38.1")]
[assembly: System.Reflection.AssemblyMetadata("RepositoryUrl", "https://github.com/Ba-La-Mod/3d-sonar-world-map")]   // 原始碼公開的網址（遊戲的外掛資訊會讀這一欄）
// 這兩行讓外掛可以用遊戲內部的東西。屬性本身用遊戲附的 MonoMod.Utils 裡那一個，**不要在這裡自己再定義一個同名的類別**：
// LuaCs 編譯別的模組的 C# 時會把所有外掛都當參考、而且看得到內部類別，自己定義的那個會跟 MonoMod.Utils 的撞名（CS0433），
// 結果所有靠 LuaCs 編譯的 C# 模組都編譯失敗（Tactical Sonar 2.0、Enhanced Autopilot 的面板變回原版就是這個原因，0.2.0 以前都有）。
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("Barotrauma")]
[assembly: System.Runtime.CompilerServices.IgnoresAccessChecksTo("BarotraumaCore")]
