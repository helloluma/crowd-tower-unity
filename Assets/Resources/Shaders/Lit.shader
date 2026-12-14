// The tower and everything on it: a colour at each corner, lit by the sun and sky.
Shader "CrowdTower/Lit"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "Light.cginc"

            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float3 col : TEXCOORD0; float3 n : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.col = fromSrgb(v.color.rgb);
                o.n = UnityObjectToWorldNormal(v.normal);
                return o;
            }
            fixed4 frag(v2f i) : SV_Target { return fixed4(i.col * lightOn(normalize(i.n)), 1); }
            ENDCG
        }
    }
}
