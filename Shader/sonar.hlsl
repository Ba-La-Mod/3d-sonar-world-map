// Ba 立體聲納台：地形、檯面、站點圈、細線、全息潛艇、泛光。參數全部是 float4，順序要跟打包程式的 Names 一樣；貼圖 Tex、Tex2 另外列。
// 12-18 起照網頁試做（07\網頁試做\啟動與北極光試做.html）的畫法改寫。
cbuffer Ba : register(b0)
{
    float4 VP0, VP1, VP2, VP3;
    float4 View;      // 焦點 x、y（地圖單位）、檯面半徑（地圖單位）、時間
    float4 Sweep;     // 掃描線角度、聲納經過秒數、聲納中心 x、y（檯面單位）
    float4 Ping;      // 聲納速度（檯面單位／秒）、強度、畫布寬、畫布高
    float4 Rad;       // 輻射前緣（戰役進度 0～1）、是否啟用、潛艇 x、y（檯面單位；掃描線和距離圈的中心）
    float4 RadColor;  // 輻射色 rgb、官方地圖寬（進度換成地圖單位）
    float4 Boot;      // 打開地圖後的秒數、地形高度倍率、1／桌面座標邊長（查戰役進度貼圖 Tex）、桌面邊長（排法單位）
    float4 Cam;       // 鏡頭位置（檯面單位：x、高度、z）
    float4 Px;        // 泛光：取樣間隔 x、y，權重，門檻
    float4 Fog;       // 戰爭迷霧：x＝到站後掃描線轉了幾圈、y＝聲納波前距離（檯面單位）；平常是 9、99（全部打開）
};
Texture2D Tex : register(t0); Texture2D Tex2 : register(t1);
SamplerState Smp : register(s0); SamplerState Smp2 : register(s1);

static const float PI2 = 6.2831853;
static const float WAKE = 0.55, FRONT = 0.95;          // 啟動：偵測波從潛艇往外，每秒 0.95 個檯面半徑
static const float3 AZ = float3(0.30, 0.62, 1.0), AH = float3(0.22, 0.74, 1.0);
// 12-21 定案（工作坊留言：地形太亮、特效太雜；在網頁試看頁選的）：地形整體亮度 75%；掃光（掃描拖尾、掃過發亮、聲納照明帶、桌面殘光）另外再乘 75%
static const float TD = 0.75, SD = 0.75;
static const float SL = 0.9;   // 12-21 定案：順時針掃描線（和它的拖尾、殘光）縮短 10%；主動聲納的範圍不變
// 海域配色（低、中、高處），順序：寒冷深穴、歐羅巴海脊、無光海原、淵洋、熱液廢土
static const float3 LOW[5] = { float3(30, 111, 106) / 255, float3(29, 106, 116) / 255, float3(28, 88, 124) / 255, float3(34, 70, 124) / 255, float3(110, 51, 42) / 255 };
static const float3 MID[5] = { float3(62, 141, 180) / 255, float3(58, 134, 168) / 255, float3(58, 105, 166) / 255, float3(76, 88, 158) / 255, float3(168, 90, 60) / 255 };
static const float3 HI[5]  = { float3(61, 126, 230) / 255, float3(58, 140, 214) / 255, float3(217, 162, 122) / 255, float3(127, 156, 214) / 255, float3(226, 190, 136) / 255 };

float4 Project(float3 s) { float4 p = float4(s, 1); return float4(dot(VP0, p), dot(VP1, p), dot(VP2, p), dot(VP3, p)); }
float Hash(float2 p) { p = frac(p * float2(123.34, 456.21)); p += dot(p, p + 45.32); return frac(p.x * p.y); }
float VN(float2 p) { float2 i = floor(p), f = frac(p); f = f * f * (3 - 2 * f); return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), f.x), lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), f.x), f.y); }
float FBM(float2 q) { return VN(q) * 0.58 + VN(q * 2.03 + 1.7) * 0.28 + VN(q * 4.1 + 4.3) * 0.14; }
float3 Pal(float f, int which)
{
    float3 r = which == 0 ? LOW[0] : which == 1 ? MID[0] : HI[0];      // 照網頁 palL：每一段整段 smoothstep 換色（不再只在最後 20%／35% 才換＝硬邊）
    [unroll] for (int k = 0; k < 4; k++)
    {
        if (f >= k) { float s = smoothstep(0, 1, f - k); r = which == 0 ? lerp(LOW[k], LOW[k + 1], s) : which == 1 ? lerp(MID[k], MID[k + 1], s) : lerp(HI[k], HI[k + 1], s); }
    }
    return r;
}
float Since(float2 q) { return Boot.x - WAKE - length(q) / FRONT; }          // 啟動波一律從桌面中心往外（地圖拖開、潛艇不在中心時也不會跟外框錯開）
float Grow(float2 q) { float g = saturate((Since(q) - 0.15) / 0.55); float f = g * 6; return (floor(f) + smoothstep(0.55, 1, frac(f))) / 6; }
// 掃描線：sw 剛掃過＝1，越久越小；回傳 x＝sw、y＝到掃描線前緣的距離（檯面單位）
float2 SweepAt(float2 u) { float2 v = u - Rad.zw; float p = frac((Sweep.x - atan2(v.y, v.x)) / PI2); return float2(1 - p, p * PI2 * length(v)); }
// 玩家聲納：整條寬的照明帶往外推，前緣最亮，後面留一小段餘光
float PingFade() { float front = Sweep.y * Ping.x; return smoothstep(2.3, 1.5, front) * smoothstep(0, 0.06, front) * Ping.y; }
float PingBand(float2 u) { float b = Sweep.y * Ping.x - length(u - Sweep.zw); return (exp(-pow(b / 0.09, 2)) + step(0, b) * exp(-b / 0.18) * 0.45) * PingFade(); }
float PingFront(float2 u) { float b = Sweep.y * Ping.x - length(u - Sweep.zw); return exp(-pow(b / 0.07, 2)) * PingFade(); }
// 聲納圈本體（檯面）：細亮芯＋後面一小段柔光
float PingRing(float2 u)
{
    float front = Sweep.y * Ping.x, q = front - length(u - Sweep.zw), w = max(fwidth(q), 1e-5);
    return (exp(-pow(q / (w * 1.3), 2)) * 0.42 + exp(-max(q, 0) * 13) * step(0, q) * 0.16) * smoothstep(2.3, 1.5, front) * smoothstep(0.985, 0.82, length(u)) * Ping.y;
}
// 戰爭迷霧（照網頁）：Tex.g＝該打開的視野（＝聲納照得到的範圍）、Tex.b＝已經打開的視野；邊緣加雜訊、柔邊。
// 新的區域要等順時針掃描線掃過、或聲納波推到，才真的打開。回傳 x＝該打開的、y＝現在打開的、z＝這一點的戰役進度（貼圖 R，輻射用）
// 省工（12-21，外觀不變）：邊緣雜訊最多 ±0.1625，貼圖值離交界 0.36～0.64 超過這個量時加不加結果都一樣（整片打開或整片沒打開），就不算
float3 FogAt(float2 u)
{
    float2 fq = (u * View.z + View.xy) * Boot.z, fz = fq * Boot.w; float3 tx = Tex.Sample(Smp, saturate(fq)).rgb;
    float nz = 0;
    [branch] if ((tx.g > 0.197 && tx.g < 0.803) || (tx.b > 0.197 && tx.b < 0.803)) { nz = (FBM(fz * 0.33 + 2.7) - 0.5) * 0.235 + (FBM(fz * 1.2 + 6.1) - 0.5) * 0.09; }
    float fT = smoothstep(0.36, 0.64, tx.g + nz), fO = smoothstep(0.36, 0.64, tx.b + nz);
    float2 v = u - Rad.zw; float p = frac((Sweep.x - atan2(v.y, v.x)) / PI2);
    float rv = max(smoothstep(0, 0.02, Fog.x - p), smoothstep(0, 0.06, Fog.y - length(u - Sweep.zw)));
    return float3(fT, max(fO, fT * rv), tx.r);
}
float LineDist(float k) { float w = max(fwidth(k), 1e-5); return abs(frac(k - 0.5) - 0.5) / w; }

// ───── 地形 ─────
struct TIn { float3 Pos : POSITION0; float4 Col : COLOR0; };
struct TOut { float4 Pos : SV_POSITION; float4 Col : COLOR0; float4 D : TEXCOORD0; float3 W : TEXCOORD1; };
TOut TerrainVS(TIn i)
{
    TOut o; float2 u = (i.Pos.xy - View.xy) / View.z; float g = Grow(u);
    o.W = float3(u.x, i.Pos.z / View.z * g * Boot.y, u.y);                          // Boot.y＝地形高度倍率（拉遠時照網頁 mix(.45,1,s)）
    o.Pos = Project(o.W); o.Col = i.Col; o.D = float4(u, i.Pos.z, i.Pos.x); return o;
}
float4 TerrainPS(TOut i) : SV_TARGET
{
    float2 u = i.D.xy; float h = i.D.z, r = length(u), t = View.w;
    clip(min(0.999 - r, h + 5));
    float f = i.Col.r * 4; float2 wq0 = (u * View.z + View.xy) * Boot.z, zq0 = wq0 * Boot.w;
    // 戰爭迷霧（照網頁）：貼圖 G＝看得到的站點周圍一圈，邊緣加雜訊、柔邊
    float3 fg = FogAt(u); float seen = fg.y, ls = 1;
    {   // 海域交界照網頁：雜訊讓兩邊地盤互相穿插（不規則領地邊緣，不是一條線）
        // 省工：海域中間（編號是整數，ze 幾乎是 0）雜訊乘出來是 0，不算；只有交界附近才算
        float2 zq = (u * View.z + View.xy) * Boot.z * Boot.w; float fz = frac(f), ze = smoothstep(0, 0.35, min(fz, 1 - fz));
        [branch] if (ze > 0.002) { f = clamp(f + (FBM(zq * 0.07 + 1.3) - 0.5) * 1.0 * ze + (FBM(zq * 0.22 + float2(3.1, 5.7)) - 0.5) * 1.4 * ze + (FBM(zq * 0.6 + 9.2) - 0.5) * 0.35 * ze, 0, 4); }
    }
    float3 low = Pal(f, 0), mid = Pal(f, 1), hi = Pal(f, 2);
    float k = h / 9, k2 = h / 45, w = fwidth(k), d = LineDist(k), d2 = LineDist(k2);
    float e = saturate(h / 165), hn = smoothstep(-20, 115, h);
    float3 c = lerp(low, mid, smoothstep(0, 0.4, e));
    float3 hs = saturate(lerp(dot(hi, 0.333).xxx, hi, 1.35)); c = lerp(c, hs, smoothstep(0.55, 0.95, e) * 0.4);
    c = lerp(c, dot(c, float3(0.3, 0.59, 0.11)).xxx, 0.08);
    float fade = 1 - smoothstep(0.12, 0.42, w);
    float core = (1 - smoothstep(0.15, 0.95, d)) * 0.34 * fade * ls, halo = exp(-d * 0.42) * 0.10 * fade * ls;
    float fd2 = 1 - smoothstep(0.1, 0.35, fwidth(k2));
    float core2 = (1 - smoothstep(0.2, 1.15, d2)) * 0.62 * (1 - smoothstep(0.75, 1, e) * 0.7) * (0.25 + 0.75 * fd2) * ls;
    float halo2 = exp(-d2 * 0.22) * 0.17 * (0.3 + 0.7 * fd2) * (0.75 + 0.5 * VN(u * 9 + float2(t * 0.3, -t * 0.22))) * ls;
    float body = (0.05 + 0.17 * smoothstep(-20, 61, h)) * (0.75 + 0.25 * e);
    float2 s = SweepAt(u); float sw = s.x;
    // 順時針掃描和主動聲納的範圍（Cam.w，檯面半徑＝1）＝戰爭迷霧在所在站的視野圈，邊緣跟迷霧一樣寬
    float RR = Cam.w, rng = fg.x * (1 - smoothstep(RR * SL, RR * 1.5 * SL, length(u - Rad.zw))), png = fg.x * (1 - smoothstep(RR, RR * 1.5, length(u - Sweep.zw)));   // 到刻度圈第二圈全亮、第三圈淡完，而且只在視野區域內
    float tr = pow(sw, 4) * 0.75 * (0.45 + 0.9 * hn) * rng * SD;
    float edT = s.y * 10, edgeT = (exp(-edT * edT * 900) * 0.5 + exp(-edT * 5) * 0.10) * rng * SD;
    float mc = max(c.r, max(c.g, c.b)); float3 lc = lerp(c, c / max(mc, 1e-3) * 0.92, 0.45);
    float3 cb = lerp(c, float3(0.10, 0.32, 0.85) * mc, 0.3 * smoothstep(0, 0.25, c.b - c.r));
    float3 o = cb * body * (1 + tr * 1.1) + lc * (core + halo + core2 + halo2) * (0.62 + tr * 0.75);
    o += float3(0.45, 0.85, 0.80) * edgeT * (1.2 + 1.8 * hn);
    float tw = pow(sw, 14) * rng * SD;                                                    // 順時針掃過：等高線和地面亮起，約 1.5 秒淡出
    o += lerp(lc, float3(0.20, 0.80, 0.62), 0.2) * (core * 1.2 + core2 + halo * 0.8 + halo2 * 0.8) * tw * 3.2 + cb * body * tw * 1.6;
    float G = PingBand(u) * png * SD, Gf = PingFront(u) * png * SD, gs = Gf * 4.5 + G * 1.2;   // 主動聲納：等高線用海域色帶一點綠亮起
    [branch] if (gs > 0.0002)   // 省工：聲納波沒照到的地方（沒打聲納、範圍外、迷霧裡、波前還沒到）這一項是 0，閃爍的雜訊不算
    {
        float flick = 0.45 + 0.75 * FBM(u * 11 + float2(-t * 0.5, t * 0.38));
        o += lerp(lc, float3(0.20, 0.80, 0.62), 0.2) * (core + core2 + halo * 0.6) * gs * (0.55 + 0.45 * hn) * flick;
    }
    // 啟動時地形長出來的邊（側對鏡頭的三角形法線是 0，要擋掉，不然泛光會擴成黑塊）
    float gw = Grow(u); float3 cr = cross(ddx(i.W), ddy(i.W)); float cl = dot(cr, cr);
    float steep = cl > 1e-14 ? smoothstep(0.25, 0.8, 1 - abs(cr.y) * rsqrt(max(cl, 1e-14))) : 0;
    o += AZ * steep * gw * (1 - gw) * 2;
    o *= lerp(0.42, 1, seen);                                                // 還沒被聲納偵測到的山體只是暗一點，不是全黑
    float xb = (Rad.x * 1.1 - fg.z) * 8000;   // 離輻射前緣多遠（不含雜訊）；fg.z＝這一點的面積排名（範圍外取最近邊緣，100% 時整片蓋到）（照網頁：0～100% 線性蓋滿整張桌面）
    [branch] if (Rad.y > 0.5 && xb > -800)   // 省工：前緣的雜訊最多 ±460，離前緣還有 800 以上的地方完全不受輻射影響（差異小於十萬分之一），不算
    {
        float2 wq = zq0; float pr = fg.z;
        float dom = 1;
        float x = xb + (FBM(wq * 0.16 + float2(t * 0.02, -t * 0.015)) - 0.5) * 700 + (FBM(wq * 0.55 - float2(t * 0.035, t * 0.02)) - 0.5) * 220;   // 前緣不規則、緩緩蠕動
        float inside = smoothstep(0, 350, x) * (0.85 + 0.15 * FBM(wq * 0.3 - t * 0.01)) * dom;
        float wave = 0.75 + 0.25 * sin(pr * 400 + h * 0.08 - t * 1.3);
        o = lerp(o, RadColor.rgb * (body * 1.5 + (core2 + halo2) * 0.5) * wave, inside * 0.62);
        o.gb *= 1 - inside * 0.75;     // 輻射區把原本的藍綠壓掉，100% 時不再透出青色
        o += RadColor.rgb * (exp(-abs(x) * 0.03) * 0.22 + step(0, x) * exp(-x * 0.006) * 0.06) * dom;
    }
    float m = smoothstep(1.0, 0.76, r) * saturate(Since(u) * 5);
    o *= TD;
    float lo = max(o.r, max(o.g, o.b)); float3 oc = o * ((1 - exp(-lo * 1.35)) / max(lo, 1e-4));
    return float4(oc * m, saturate(body * 2.6 + core2 * 0.25 + G * core2 * hn * 0.3) * 0.9 * m);
}

// ───── 檯面 ─────
struct FIn { float3 Pos : POSITION0; float4 Col : COLOR0; float2 UV : TEXCOORD0; };
struct FOut { float4 Pos : SV_POSITION; float4 Col : COLOR0; float2 UV : TEXCOORD0; };
FOut SceneVS(FIn i) { FOut o; o.Pos = Project(i.Pos); o.Col = i.Col; o.UV = i.UV; return o; }
float Thin(float x, float w) { float p = max(fwidth(x), 1e-5); float a = abs(x); return (1 - smoothstep(p * 0.4 + w, p * 1.4 + w, a)); }
float Arc(float a, float from, float len) { float t = frac((a - from) / PI2) * PI2; return smoothstep(0, 0.05, t) * (1 - smoothstep(len - 0.05, len, t)); }
// 外框零件：啟動波擴到桌緣才由內往外閃爍亮起，先藍再轉回原色。x＝亮度、yzw＝顏色
float4 FrameOn(float re, float3 col)
{
    float a = Boot.x, s0 = 0.42 + max(0, re * 10 - 10) * 0.06, k = saturate((a - s0) / 0.3);
    float fl = k < 1 ? 0.35 + 0.65 * fmod(floor(a * 34 + re * 70), 2) : 1;
    float tb = saturate((a - s0 - 0.25) / 0.45); tb = tb * tb * (3 - 2 * tb);
    return float4(k * fl, lerp(float3(0.165, 0.565, 1.0), col, tb));
}
float Dots(float2 u)
{
    float2 m = (u * View.z + View.xy) / 27, g = frac(m) - 0.5;
    float gw = max(fwidth(m.x) + fwidth(m.y), 0.02);
    return (1 - smoothstep(0.03, 0.03 + min(gw * 0.6, 0.16), length(g))) * (1 - smoothstep(0.5, 1.2, gw));
}
float4 FloorPS(FOut i) : SV_TARGET
{
    float2 u = i.UV; float r = length(u), an = atan2(u.y, u.x), t = View.w;
    float inside = 1 - smoothstep(0.985, 1.0, r), far = smoothstep(2.6, 0.9, r);
    float3 fg = FogAt(u); float RR = Cam.w, png = fg.x * (1 - smoothstep(RR, RR * 1.5, length(u - Sweep.zw)));     // 聲納範圍（照網頁）
    float dotv = Dots(u);
    float pingRes = step(0, Sweep.y * Ping.x - length(u - Sweep.zw)) * exp(-max(Sweep.y - length(u - Sweep.zw) / max(Ping.x, 1e-3), 0) * 1.35) * PingFade() * png * SD;
    float3 c = float3(0.006, 0.026, 0.037) * (1.25 - 0.45 * min(r, 1.6));
    c += float3(0.20, 0.42, 0.46) * dotv * (0.10 + 0.14 * inside + pingRes * 0.5 * inside) * far;
    float2 v = u - Rad.zw; float rs = length(v);                              // 從潛艇量的距離
    float q = abs(frac(rs * 4 + 0.5) - 0.5) / 4, qp = max(fwidth(rs), 1e-5);
    float3 ringC = float3(0.22, 0.50, 0.48) * ((1 - smoothstep(0.4, 1.4, q / qp)) * 0.20 + exp(-q * 88) * 0.03) * inside * step(0.12, rs) * saturate(1 - (rs * 4 - 1) / 3.5) * 1.25;   // 距離刻度圈是裝飾：不受聲納範圍和迷霧影響，由內到外越來越淡
    c += ringC;
    c += inside * float3(0.45, 0.85, 0.80) * PingRing(u) * png;
    c *= lerp(0.12, 1, saturate(Since(u) * 6 + 1));                          // 啟動波還沒到的地方先暗著
    // 外框：細線＋柔光、刻度、慢慢轉的弧（最外兩條細圈已拿掉）
    float3 rim = float3(0.60, 0.85, 0.80);
    float4 f0 = FrameOn(1.012, rim), f1 = FrameOn(0.995, rim), f2 = FrameOn(1.045, rim), f3 = FrameOn(1.078, rim);
    c += f0.yzw * f0.x * (Thin(r - 1.012, 0.0008) * 0.45 + exp(-abs(r - 1.012) * 70) * 0.07);
    float ta = abs(frac(an / PI2 * 180 + 0.5) - 0.5) / 180 * PI2 * r, tp = max(min(fwidth(u.x) + fwidth(u.y), 0.02) * 0.7, 1e-5), major = step(abs(frac(an / PI2 * 12 + 0.5) - 0.5) * 15, 0.5);
    c += f1.yzw * f1.x * (1 - smoothstep(0.4, 1.4, ta / tp)) * step(0.995 - 0.016 - 0.024 * major, r) * step(r, 0.995) * (0.16 + 0.14 * major);
    float a1 = saturate(Arc(an - t * 0.04, 0.2, 1.5) + Arc(an - t * 0.04, 3.3, 1.1)), a2 = saturate(Arc(an + t * 0.06, 1.9, 1.9) + Arc(an + t * 0.06, 5.0, 1.2));
    c += f2.yzw * f2.x * a1 * (Thin(r - 1.045, 0.0022) * 0.42 + exp(-abs(r - 1.045) * 60) * 0.07);
    c += f3.yzw * f3.x * a2 * (Thin(r - 1.078, 0.0004) * 0.34);
    float2 P = u * 10; float gw = fwidth(P.x * 5);                           // 要用到相鄰像素的量放在判斷外面，下面才能真的跳過
    [branch] if (Boot.x < 3)                                                 // 啟動：中心一閃、往外推的亮波和點陣（開機 3 秒後整段不算）
    {
        float a = Boot.x, b = saturate((a - 0.08) / 0.42), fr = (1 - pow(1 - b, 3)) * 10, fd = exp(-max(a - 0.42, 0) * 5) * step(0.08, a);
        float R = r * 10, RS = r * 10, ins = 1 - smoothstep(9.85, 10, R);
        float2 gq = frac(P * 5) - 0.5;
        float dm = (1 - smoothstep(0.12, 0.12 + gw * 1.5, length(gq))) * (1 - smoothstep(0.3, 0.6, gw));
        c += AZ * smoothstep(fr + 0.04, fr - 0.3, RS) * ins * (0.16 + 0.55 * dm) * fd + AZ * exp(-RS * 0.6) * 0.7 * fd;
        c += (AH * exp(-pow((RS - fr) / 0.05, 2)) * 1.5 + AZ * exp(-abs(RS - fr) * 1.4) * 0.45) * fd * smoothstep(10.6, 9.7, R);
        float ig = smoothstep(0, 0.02, a) * (1 - smoothstep(0.1, 0.3, a)) * (0.55 + 0.45 * step(0.5, frac(a * 26)));
        c += AH * (exp(-RS * RS * 30) * 3 + exp(-RS * 2.5) * 0.5) * ig;
    }
    float xb = (Rad.x * 1.1 - fg.z) * 8000;
    [branch] if (Rad.y > 0.5 && xb > -800 && inside > 0)                     // 省工：桌面外、離輻射前緣還很遠的地方不算（同地形）
    {
        float2 bq = (u * View.z + View.xy) * Boot.z, wq = bq * Boot.w; float dom = 1;
        float x = xb + (FBM(wq * 0.16 + float2(t * 0.02, -t * 0.015)) - 0.5) * 700 + (FBM(wq * 0.55 - float2(t * 0.035, t * 0.02)) - 0.5) * 220;
        c = lerp(c, c * 0.5 + RadColor.rgb * 0.075, smoothstep(0, 350, x) * inside * dom);          // 只畫在桌面內（照網頁）
        c += RadColor.rgb * (exp(-abs(x) * 0.03) * 0.14 + step(0, x) * exp(-x * 0.006) * 0.04) * inside * dom;
    }
    {   // 戰爭迷霧：檯面在迷霧裡變暗（只在桌面內）
        float fk = lerp(0.5, 1, fg.y);
        c = lerp(c, c * fk + ringC * (1 - fk) * lerp(0.12, 1, saturate(Since(u) * 6 + 1)), inside);   // 刻度圈補回原本亮度
    }
    return float4(c, 1);
}
// 桌面外圍（離桌心 1.2 個半徑以外）：只有底色、淡淡的點陣、開機時中心那一閃的餘光，跟 FloorPS 在那個範圍算出來的一樣。
// 省工（12-21，外觀不變）：外圍占畫面三到四成，那裡迷霧、刻度圈、聲納圈、外框、輻射全部是 0，不必跑整段檯面著色
float4 FloorFarPS(FOut i) : SV_TARGET
{
    float2 u = i.UV; float r = length(u), far = smoothstep(2.6, 0.9, r);
    float3 c = float3(0.006, 0.026, 0.037) * (1.25 - 0.45 * min(r, 1.6));
    c += float3(0.20, 0.42, 0.46) * Dots(u) * 0.10 * far;
    c *= lerp(0.12, 1, saturate(Since(u) * 6 + 1));
    [branch] if (Boot.x < 3) { float a = Boot.x, fd = exp(-max(a - 0.42, 0) * 5) * step(0.08, a); c += AZ * exp(-r * 10 * 0.6) * 0.7 * fd; }
    return float4(c, 1);
}
// 掃描線在檯面上的殘光：只畫在沒有地形的空處（深度測試擋掉有地形的地方），疊加
float4 FloorSweepPS(FOut i) : SV_TARGET
{
    float2 u = i.UV; float r = length(u); float inside = 1 - smoothstep(0.985, 1.0, r), far = smoothstep(2.6, 0.9, r);
    float2 s = SweepAt(u); float tr = pow(s.x, 5), tw = pow(s.x, 14), ed = s.y, rs = length(u - Rad.zw), rng = FogAt(u).x * (1 - smoothstep(Cam.w * SL, Cam.w * 1.5 * SL, rs));
    float3 c = float3(0.20, 0.42, 0.46) * Dots(u) * (tr * 0.35 + tw * 1.2) * far * inside
             + (float3(0.07, 0.27, 0.26) * tr * 0.34 + float3(0.05, 0.20, 0.20) * tw * 0.5) * inside
             + inside * float3(0.45, 0.85, 0.80) * (exp(-ed * ed * 90000) * 0.30 + exp(-ed * 45) * 0.06) * smoothstep(0.02, 0.15, rs);
    c *= saturate(Since(u) * 6 + 1) * rng * SD;
    return float4(c, 0);
}

// ───── 站點圈（照網頁）：UV.x 每 4 一格記種類；顏色透明度＝桌緣淡出×啟動波。四邊形半徑＝網頁 1.32 單位 ─────
// 0／1 一般站點（暗／亮）：固定細圈 0.42＋往外擴散的細圈 0.68→1.29；2 任務、3 事件、4 遭襲：兩道錯開半圈的粗圈 0.5→1.2（遭襲較快）；
// 5 潛艇正下方的光點：實心小點＋擴散圈（四邊形半徑 0.35）；6 柔光點（站點底光、事件光點、潛艇光暈、塵點；面向鏡頭）
float Band(float r, float a, float b) { float c = (a + b) * 0.5, h = (b - a) * 0.5; return Thin(r - c, h); }
float Glow(float r) { return r < 0.18 ? lerp(1, 0.75, r / 0.18) : r < 0.4 ? lerp(0.75, 0.2, (r - 0.18) / 0.22) : r < 1 ? lerp(0.2, 0, (r - 0.4) / 0.6) : 0; }
float4 RingPS(FOut i) : SV_TARGET
{
    float kind = floor((i.UV.x + 2) / 4); float2 uv = float2(i.UV.x - kind * 4, i.UV.y); float r = length(uv), t = View.w;
    float an = 0, aa = 0;                                                    // 一般混色、疊加
    if (kind < 1.5)
    {
        float k = 1 / 1.32, ph = frac(t * 0.35), g = 1 + ph * 0.9;
        an = Band(r, 0.42 * k, 0.438 * k) * (kind > 0.5 ? 0.82 : 0.42) + Band(r, 0.68 * k * g, 0.69 * k * g) * 0.55 * (1 - ph);
    }
    else if (kind < 4.5)
    {
        float k = 1 / 1.32, sp = kind > 3.5 ? 0.8 : 0.35;
        for (int n = 0; n < 2; n++) { float ph = frac(t * sp + n * 0.5), g = 1 + ph * 1.4; aa += Band(r, 0.5 * k * g, 0.55 * k * g) * (1 - ph) * 0.8; }
    }
    else if (kind < 5.5)
    {
        float k = 1 / 0.35, ph = frac(t * 0.9), g = 1 + ph * 1.6;
        aa = (1 - smoothstep(0.06 * k - fwidth(r), 0.06 * k, r)) * (0.75 + 0.25 * sin(t * 3)) + Band(r, 0.09 * k * g, 0.13 * k * g) * 0.7 * (1 - ph);
    }
    else if (kind > 7.5) { float k = 1 / 1.32; an = Band(r, 0.42 * k, 0.438 * k); }                               // 8 不動的細圈（一般站點、極簡標記）
    else if (kind > 6.5) { float k = 1 / 0.35; aa = 1 - smoothstep(0.06 * k - fwidth(r), 0.06 * k, r); }          // 7 檯面上的掃描線起點：只有實心小點
    else { aa = Glow(r); }
    an *= i.Col.a; aa *= i.Col.a;
    return float4(i.Col.rgb * (an + aa), an);
}

// ───── 細線：位置直接是畫布像素 ─────
FOut LineVS(FIn i) { FOut o; o.Pos = float4(i.Pos.x / Ping.z * 2 - 1, 1 - i.Pos.y / Ping.w * 2, 0, 1); o.Col = i.Col; o.UV = i.UV; return o; }
float4 LinePS(FOut i) : SV_TARGET
{
    float x = abs(i.UV.x), a = (1 - smoothstep(0.08, 0.34, x)) * 0.85 + exp(-x * 4.5) * 0.20 * (1 - x);
    a *= i.UV.y;
    return float4(i.Col.rgb * a, a * 0.5) * i.Col.a;
}

// ───── 漸層底：UV.y 是透明度 ─────
float4 FillPS(FOut i) : SV_TARGET { float a = i.Col.a * smoothstep(0, 1, i.UV.y); return float4(i.Col.rgb * a, a); }

// ───── 全息潛艇：深色實體＋邊緣光；前燈：菲涅耳光束。顏色欄放法線，UV 放沿艇身位置 ─────
struct HOut { float4 Pos : SV_POSITION; float3 N : TEXCOORD0; float3 V : TEXCOORD1; float2 L : TEXCOORD2; float4 Col : COLOR0; };
HOut HoloVS(FIn i) { HOut o; o.Pos = Project(i.Pos); o.N = i.Col.rgb * 2 - 1; o.V = Cam.xyz - i.Pos; o.L = i.UV; o.Col = i.Col; return o; }
float4 HoloPS(HOut i) : SV_TARGET
{
    float t = View.w, fr = pow(1 - saturate(abs(dot(normalize(i.N), normalize(i.V)))), 2.2);
    float ln = 0.72 + 0.28 * smoothstep(0.25, 0.5, abs(frac(i.L.y * 26 - t * 0.7) - 0.5));
    if (Px.w > 0.5) { float a = i.Col.a; return float4(float3(6, 24, 28) / 255 * a, a); }          // 移動中的陣營潛艇：平面深色實體（網頁 0x06181c）
    float3 col = float3(0.035, 0.15, 0.17) + float3(0.10, 0.62, 0.56) * fr * 0.38;
    float q = floor(t * 7), vg = step(0.93, frac(sin(q * 91.7) * 4375.5)) * step(0.5, frac(sin((q + 3) * 91.7) * 4375.5));   // 偶爾閃暗一下
    return float4(col * ln * (1 - vg * 0.45), 1);
}
float4 BeamPS(HOut i) : SV_TARGET
{
    float t = View.w, fr = pow(saturate(abs(dot(normalize(i.N + 1e-5), normalize(i.V)))), 1.1);
    float tt = saturate(i.L.x), len = pow(1 - tt, 1.6) * smoothstep(0, 0.06, tt);
    float dust = 0.65 + 0.35 * VN(float2(i.L.y * 3, tt * 7 - t * 1.1)) * VN(float2(i.L.y * 5 + 3, tt * 12 - t * 1.7));
    float fl = 0.92 + 0.08 * sin(t * 7.3) * sin(t * 3.1);
    float3 bc = Px.w > 0.5 ? Px.rgb : float3(0.12, 0.62, 0.55);                                   // 陣營潛艇的光束用陣營色
    return float4(bc * i.Col.a * fr * len * dust * fl * 1.1, 0);
}

// ───── 泛光：整個畫面取出亮處，多層模糊後疊回去 ─────
struct QOut { float4 Pos : SV_POSITION; float2 UV : TEXCOORD0; };
QOut QuadVS(FIn i) { QOut o; o.Pos = float4(i.Pos.xy, 0, 1); o.UV = i.UV; return o; }
float4 BrightPS(QOut i) : SV_TARGET { float3 c = Tex.Sample(Smp, i.UV).rgb; if (!(all(c >= 0) && all(c < 1e4))) { c = 0; } float l = max(c.r, max(c.g, c.b)); return float4(c * smoothstep(Px.w, Px.w + 0.5, l), 1); }
float4 BlurPS(QOut i) : SV_TARGET
{
    float2 d = Px.xy; float3 c = Tex.Sample(Smp, i.UV).rgb * 0.2270;
    c += (Tex.Sample(Smp, i.UV + d * 1.3846).rgb + Tex.Sample(Smp, i.UV - d * 1.3846).rgb) * 0.3162;
    c += (Tex.Sample(Smp, i.UV + d * 3.2308).rgb + Tex.Sample(Smp, i.UV - d * 3.2308).rgb) * 0.0703;
    return float4(c, 1);
}
float4 AddPS(QOut i) : SV_TARGET
{
    float2 u = i.UV; float tm = View.w;                                                       // 泛光像隔著水一樣輕輕晃（照網頁）
    float2 du = float2(sin(u.y * 38 + tm * 1.7) + sin(u.x * 23 - tm * 1.3), cos(u.x * 31 + tm * 1.5) + cos(u.y * 19 - tm * 1.1)) * 0.0018;
    return float4(Tex.Sample(Smp, u + du * Px.x).rgb * Px.z, 0);
}
float4 CombinePS(QOut i) : SV_TARGET
{
    float3 c = Tex.Sample(Smp, i.UV).rgb + Tex2.Sample(Smp2, i.UV).rgb * 1.25;
    float l = max(c.b, max(c.r, c.g)), lx = max(l - 0.75, 0), lo = min(l, 0.75) + lx / (1 + lx * 2.2); c *= lo / max(l, 1e-4);
    float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b)), sat = (mx - mn) / max(mx, 1e-4);
    float3 dir = mx - mn > 0.03 ? (c - mn) / (mx - mn) : float3(0.25, 0.55, 1.0);
    c = lerp(c, mx * (0.3 + 0.7 * dir), smoothstep(0.55, 0.8, mx) * (1 - smoothstep(0.15, 0.3, sat)) * 0.6);   // 太亮的地方往原本的色相推，不要變白
    return float4(c, 1);
}
