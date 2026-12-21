# 3D Sonar World Map 立體聲納世界地圖

Source code of the Barotrauma mod **3D Sonar World Map** (version 0.3.3).

- Steam Workshop: https://steamcommunity.com/sharedfiles/filedetails/?id=3857813694
- Try it in your browser: https://ba-sonar-map.pages.dev/

The game shows a "custom code" warning for every mod that contains code. This repository is here so that anyone can check what the code does.

## What the code does

- Replaces the drawing of the campaign map on your own screen. Client-side only.
- No network access. It does not start other programs or load other libraries.
- Files it reads: the shader (`Shaders/sonarmap3d.mgfxo`) and the reporter pictures (`Shaders/reporters.png`) in its own mod folder, and its own settings file.
- Files it writes: `ModConfigs/SonarMap3D.txt` in the game's data folder, which stores whether the news reporter is shown. The two hotkeys (Space and F8 by default) are stored by the game's own Mod Settings system, in `ModData/<mod name>/` inside the game's save folder, and only if you change them.
- It also checks whether another enabled mod already replaces the campaign map (by looking for one file name in that mod's folder), and steps aside if so.
- Does not touch your save.

## Files

- `Source/` : the C# plugin (loaded through the game's `PluginInfo.xml`)
- `Shader/sonar.hlsl` : the shader, compiled and packed into `sonarmap3d.mgfxo`
- `PluginInfo.xml`, `filelist.xml` : the mod's package files

The comments in the code are written in Traditional Chinese.

This mod was made with the help of AI.

---

潛淵症模組「立體聲納世界地圖」的原始碼（0.3.3 版）。遊戲對所有含程式碼的模組都會跳出警告，原始碼公開在這裡讓任何人都能檢查。

- 只改自己畫面上的戰役大地圖，純客戶端。
- 沒有任何連網的程式碼，不啟動其他程式，不載入其他程式庫。
- 讀取的檔案：模組資料夾裡的著色器和播報員圖片，以及自己的設定檔。寫入的檔案是 `ModConfigs/SonarMap3D.txt`，內容只有播報員開或關；兩個熱鍵（預設空白鍵、F8）改過之後，由遊戲自己的「模組設置」功能存在存檔資料夾的 `ModData/<模組名稱>/` 裡。
- 另外會檢查其他已啟用的模組是不是已經換掉大地圖（只看對方資料夾裡有沒有某個檔名），有的話就讓出。
- 不碰存檔。

本模組有借助 AI 協助製作
