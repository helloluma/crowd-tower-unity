// Lamps, lit windows and floor markings: a colour at each corner, shown as it is.
Shader "CrowdTower/Glow"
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

            struct appdata { float4 vertex : POSITION; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float3 col : TEXCOORD0; };

            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.col = fromSrgb(v.color.rgb); return o; }
            fixed4 frag(v2f i) : SV_Target { return fixed4(i.col, 1); }
            ENDCG
        }
    }
}
