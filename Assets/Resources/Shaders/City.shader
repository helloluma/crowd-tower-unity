// The city round the tower: plain boxes, with windows drawn on by the shader and haze with distance. uv.x is each block's seed; below zero is the ground.
Shader "CrowdTower/City"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            #include "Light.cginc"

            float3 _Haze, _Street, _Roof, _WallA, _WallB, _GlassA, _GlassB, _Lamp;
            float _LookDepth;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; float3 w : TEXCOORD0; float3 n : TEXCOORD1; float2 seedDepth : TEXCOORD2; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.w = v.vertex.xyz; o.n = v.normal;
                o.seedDepth = float2(v.uv.x, -UnityObjectToViewPos(v.vertex).z);
                return o;
            }
            float hash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.n), col = i.seedDepth.x < 0.0 ? _Street : _Roof;
                float seed = i.seedDepth.x;
                if (abs(n.y) < 0.5)
                {
                    // the pattern is laid out in the browser version's axes (z flipped), so both versions show the same windows
                    float2 g = float2((abs(n.x) > 0.5 ? -i.w.z : i.w.x) / 3.2, i.w.y / 3.6), f = frac(g);
                    float pane = step(0.18, f.x) * step(f.x, 0.82) * step(0.22, f.y) * step(f.y, 0.78);
                    float k = hash(floor(g) + seed * 91.7 + float2(n.x, -n.z) * 13.0);
                    col = lerp(lerp(_WallA, _WallB, seed), k > 0.91 ? _Lamp : lerp(_GlassA, _GlassB, k), pane);
                }
                col *= lightOn(n);
                // haze thickens behind the point looked at, wherever the camera has turned to (_LookDepth: how far off that point is)
                col = lerp(col, _Haze, smoothstep(30.0, 750.0, i.seedDepth.y - _LookDepth) * 0.9);
                return fixed4(col, 1);
            }
            ENDCG
        }
    }
}
