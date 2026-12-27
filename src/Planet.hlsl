// One planet, nothing else: a lit ball with a map on it, a soft edge glow, and rings for Saturn (ps_3_0).
sampler2D Surf : register(s1);
sampler2D Ring : register(s2);
float4 V : register(c0);   // size of the square, radius, glows (sun), has rings
float4 X : register(c1);   // rows of the turn from screen to planet
float4 Y : register(c2);
float4 Z : register(c3);
float4 G : register(c4);   // glow colour, opacity
static const float PI = 3.14159265;
static const float3 Sun = float3(-0.50, 0.42, 0.757);
float3 turn(float3 v) { return float3(dot(X.xyz, v), dot(Y.xyz, v), dot(Z.xyz, v)); }

float4 main(float2 uv : TEXCOORD) : COLOR {
  float2 d = (uv - 0.5) * V.x / V.y; d.y = -d.y;
  float len = length(d), z = sqrt(saturate(1 - len * len));
  float edge = saturate((1 - len) * V.y + 0.5);
  float glow = saturate(1 - (len - 1) * 5.5); glow = glow * glow * glow * (V.z > 0.5 ? 0.75 : 0.30) * saturate(0.75 - 0.5 * d.x + 0.4 * d.y);
  float4 o = float4(G.rgb * glow, glow);
  if (edge > 0) {
    float3 n = float3(d, z), q = turn(n);
    float3 c = tex2Dlod(Surf, float4(atan2(q.x, q.z) / (2 * PI) + 0.5, 0.5 - asin(clamp(q.y, -1, 1)) / PI, 0, 0)).rgb;
    float light = V.z > 0.5 ? 0.72 + 0.45 * z : 0.07 + 1.12 * saturate(dot(n, Sun) * 0.92 + 0.10);
    float rim = (1 - z) * (1 - z) * (1 - z);
    c = c * light + G.rgb * rim * (V.z > 0.5 ? 0.6 : 0.55 * saturate(dot(n, Sun) + 0.35));
    o = lerp(o, float4(saturate(c), 1), edge);
  }
  if (V.w > 0.5) {
    float3 a = turn(float3(d, 0)), v = turn(float3(0, 0, -1));
    float t = -a.y / (abs(v.y) < 0.001 ? 0.001 : v.y); float3 h = a + v * t;
    float k = (length(h.xz) - 1.24) / 1.03;
    if (k > 0 && k < 1 && (len > 1 || -t > z)) {
      float al = tex2Dlod(Ring, float4(k, 0.5, 0, 0)).a * saturate(k * 30) * saturate((1 - k) * 30);
      float3 s = turn(Sun); float along = dot(h, s);
      float lit = along < 0 ? smoothstep(0.92, 1.04, length(h - s * along)) * 0.9 + 0.1 : 1;
      o = lerp(o, float4(float3(0.93, 0.84, 0.68) * (0.5 + 0.5 * al) * lit, 1), al);
    }
  }
  return o * G.a;
}
