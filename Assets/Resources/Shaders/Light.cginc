// One sun and one sky for everything, the same sum the browser version uses: sky light from above fading to ground light from below, plus the sun.
float3 _SunDir, _Sun, _Sky, _Ground;
float3 lightOn(float3 n) { return lerp(_Ground, _Sky, 0.5 + 0.5 * n.y) + _Sun * max(dot(n, _SunDir), 0.0); }
// Vertex colours arrive as sRGB bytes; the lighting is done in linear light.
float3 fromSrgb(float3 c) { return c <= 0.04045 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4); }
