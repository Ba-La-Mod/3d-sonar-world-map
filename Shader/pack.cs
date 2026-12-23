// 用 Windows 內建的 d3dcompiler_47 編譯 HLSL，再包成遊戲 MonoGame 認得的 MGFX 第 8 版（DX11）
// 參數：Names 是 float4（放在 cbuffer，順序要跟 hlsl 一樣）；Textures 是貼圖（t0、t1，各配一個線性、夾邊的取樣器）
using System; using System.IO; using System.Runtime.InteropServices; using System.Text;
class P {
  [DllImport("d3dcompiler_47.dll")] static extern int D3DCompile(byte[] src, IntPtr len, string name, IntPtr def, IntPtr inc, string entry, string target, uint f1, uint f2, out IntPtr code, out IntPtr err);
  static byte[] Blob(IntPtr b) { var vt = Marshal.ReadIntPtr(b); var gp = Marshal.GetDelegateForFunctionPointer<G>(Marshal.ReadIntPtr(vt, 3 * IntPtr.Size)); var gs = Marshal.GetDelegateForFunctionPointer<G>(Marshal.ReadIntPtr(vt, 4 * IntPtr.Size)); var r = new byte[(int)gs(b)]; Marshal.Copy(gp(b), r, 0, r.Length); return r; }
  [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr G(IntPtr t);
  static readonly string[] Names = { "VP0", "VP1", "VP2", "VP3", "View", "Sweep", "Ping", "Rad", "RadColor", "Boot", "Cam", "Px", "Fog" };
  static readonly string[] Textures = { "Tex", "Tex2" };
  // 名稱、頂點著色器、像素著色器、像素著色器用幾張貼圖
  static readonly (string, string, string, int)[] Tech = {
    ("Terrain","TerrainVS","TerrainPS",1), ("Floor","SceneVS","FloorPS",1), ("Ring","SceneVS","RingPS",0), ("Line","LineVS","LinePS",0), ("Fill","LineVS","FillPS",0),
    ("FloorSweep","SceneVS","FloorSweepPS",0), ("Holo","HoloVS","HoloPS",0), ("Beam","HoloVS","BeamPS",0),
    ("Bright","QuadVS","BrightPS",1), ("Blur","QuadVS","BlurPS",1), ("Add","QuadVS","AddPS",1), ("Combine","QuadVS","CombinePS",2),
    ("FloorFar","SceneVS","FloorFarPS",0) };
  static int Main(string[] a) {
    var src = File.ReadAllBytes(a[0]); if (src.Length > 2 && src[0] == 0xEF) src = src[3..];
    var ms = new MemoryStream(); var w = new BinaryWriter(ms);
    w.Write((byte)1); w.Write("Ba"); w.Write((short)(Names.Length * 16)); w.Write((byte)Names.Length);
    for (int i = 0; i < Names.Length; i++) { w.Write((byte)i); w.Write((ushort)(i * 16)); }
    w.Write((byte)(Tech.Length * 2));
    foreach (var t in Tech) for (int s = 0; s < 2; s++) {
      string entry = s == 0 ? t.Item2 : t.Item3;
      int hr = D3DCompile(src, (IntPtr)src.Length, "sonar", IntPtr.Zero, IntPtr.Zero, entry, s == 0 ? "vs_4_0" : "ps_4_0", 1u << 15, 0, out var code, out var err);
      if (err != IntPtr.Zero) Console.WriteLine(entry + ": " + Encoding.ASCII.GetString(Blob(err)));
      if (hr < 0) return 1; var b = Blob(code);
      w.Write(s == 0); w.Write(b.Length); w.Write(b);
      int n = s == 0 ? 0 : t.Item4; w.Write((byte)n);
      for (int k = 0; k < n; k++) {
        w.Write((byte)0); w.Write((byte)k); w.Write((byte)k); w.Write(true);                 // 2D 取樣器、貼圖槽、取樣器槽、附狀態
        w.Write((byte)1); w.Write((byte)1); w.Write((byte)1); w.Write(0); w.Write((byte)0);   // 夾邊 U V W、邊框色（4 位元組）、線性
        w.Write(0); w.Write(0); w.Write(0f);                                                  // 各向異性、最大 mip、mip 偏移
        w.Write(Textures[k]); w.Write((byte)(Names.Length + k)); }
      w.Write((byte)1); w.Write((byte)0); w.Write((byte)0); }
    w.Write((byte)(Names.Length + Textures.Length));
    foreach (var n in Names) { w.Write((byte)1); w.Write((byte)3); w.Write(n); w.Write(""); w.Write((byte)0); w.Write((byte)1); w.Write((byte)4); w.Write((byte)0); w.Write((byte)0); for (int i = 0; i < 4; i++) w.Write(0f); }
    foreach (var n in Textures) { w.Write((byte)3); w.Write((byte)7); w.Write(n); w.Write(""); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0); }
    w.Write((byte)Tech.Length);
    for (int i = 0; i < Tech.Length; i++) { w.Write(Tech[i].Item1); w.Write((byte)0); w.Write((byte)1); w.Write("P0"); w.Write((byte)0); w.Write((byte)(i * 2)); w.Write((byte)(i * 2 + 1)); w.Write(false); w.Write(false); w.Write(false); }
    var body = ms.ToArray(); int key = 17; foreach (var x in body) key = unchecked(key * 31 + x);
    using (var f = new BinaryWriter(File.Create(a[1]))) { f.Write(Encoding.ASCII.GetBytes("MGFX")); f.Write((byte)8); f.Write((byte)1); f.Write(key); f.Write(body); }
    Console.WriteLine("OK " + (body.Length + 10)); return 0; } }
