// A person: a baked body bent in the vertex shader. Each instance names two rows of the motion texture and how to blend them (_Anim: row, row, blend);
// a row holds a 3 x 4 matrix for each of the 22 bones, three texels a bone. A blend of 2 or more marks the person under the pointer, who is lit up. The sheet's left three quarters is the body, where alpha marks clothes
// (0.6) from skin (1.0); each wearer's clothes are recoloured by their own turn of the colour wheel (_Shade.w) and tint (_Anim.w).
Shader "CrowdTower/People"
{
    Properties { _MainTex ("Texture", 2D) = "white" {} }
    SubShader
    {
        Tags { "RenderType" = "TransparentCutout" "Queue" = "AlphaTest" }
        Pass
        {
            AlphaToMask On
            Cull Off   // hair is flat cards, seen from both sides
            CGPROGRAM
// Upgrade NOTE: excluded shader from OpenGL ES 2.0 because it uses non-square matrices
#pragma exclude_renderers gles
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling
            #include "UnityCG.cginc"
            #include "Light.cginc"

            sampler2D _MainTex;
            Texture2D<float4> _Bones;
            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Anim)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Shade)
            UNITY_INSTANCING_BUFFER_END(Props)

            struct appdata
            {
                float4 vertex : POSITION; float3 normal : NORMAL; float2 uv : TEXCOORD0;
                float4 bones : TEXCOORD1; float4 weights : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float3 n : TEXCOORD1; float3 shade : TEXCOORD2; float2 turn : TEXCOORD3; float3 dye : TEXCOORD4; float4 eye : TEXCOORD5; };

            float3x4 bone(float b, int row)
            {
                int x = (int)(b + 0.5) * 3;
                return float3x4(_Bones.Load(int3(x, row, 0)), _Bones.Load(int3(x + 1, row, 0)), _Bones.Load(int3(x + 2, row, 0)));
            }
            float3x4 skin(float4 b, float4 w, float row)
            {
                int r = (int)(row + 0.5);
                return bone(b.x, r) * w.x + bone(b.y, r) * w.y + bone(b.z, r) * w.z + bone(b.w, r) * w.w;
            }

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                float4 anim = UNITY_ACCESS_INSTANCED_PROP(Props, _Anim);
                float hot = step(1.5, anim.z);
                anim.z -= 2.0 * hot;
                float3x4 m = skin(v.bones, v.weights, anim.x);
                if (anim.z > 0.001) m = m * (1.0 - anim.z) + skin(v.bones, v.weights, anim.y) * anim.z;
                float3 p = mul(m, float4(v.vertex.xyz, 1.0));
                float3 n = mul((float3x3)m, v.normal);
                o.pos = UnityObjectToClipPos(float4(p, 1.0));
                o.n = mul((float3x3)unity_ObjectToWorld, n);
                o.eye = float4(_WorldSpaceCameraPos - mul(unity_ObjectToWorld, float4(p, 1.0)).xyz, hot);
                o.uv = v.uv;
                float4 shade = UNITY_ACCESS_INSTANCED_PROP(Props, _Shade);
                o.shade = shade.rgb;
                o.turn = float2(cos(shade.w), sin(shade.w));
                o.dye = 0.55 + 0.45 * cos(anim.w + float3(0.0, 2.0944, 4.1888));
                return o;
            }

            fixed4 frag(v2f i, fixed facing : VFACE) : SV_Target
            {
                fixed4 t = tex2D(_MainTex, i.uv);
                float3 c = t.rgb;
                float edge = 1.0;
                if (i.uv.x < 0.75)
                {
                    // the body: turn the clothes' colours round the grey axis, leaving skin as it is
                    float cloth = saturate((1.0 - t.a) * 2.5);
                    const float3 k = 0.57735;
                    float3 worn = max(c * i.turn.x + cross(k, c) * i.turn.y + k * dot(k, c) * (1.0 - i.turn.x), 0.0);
                    // greys, blacks and whites have no colour to turn, so they take some of the wearer's tint
                    float hi = max(c.r, max(c.g, c.b)), lo = min(c.r, min(c.g, c.b));
                    float grey = 1.0 - saturate((hi - lo) / max(hi, 0.001) * 3.0);
                    worn = lerp(worn, dot(c, float3(0.2126, 0.7152, 0.0722)) * i.dye * 1.6, grey * 0.45);
                    c = lerp(c, worn, cloth);
                }
                else
                {
                    clip(t.a - 0.35);   // hair and lashes are cut out of flat cards
                    edge = saturate((t.a - 0.5) / max(fwidth(t.a), 0.0001) + 0.5);
                }
                float3 n = normalize(i.n) * (facing > 0 ? 1.0 : -1.0);
                c *= i.shade * lightOn(n);
                // the person under the pointer: a little brighter, with a warm light round their outline
                float rim = 1.0 - saturate(dot(n, normalize(i.eye.xyz)));
                c = c * (1.0 + 0.25 * i.eye.w) + float3(1.0, 0.9, 0.7) * (rim * rim * 0.8 * i.eye.w);
                return fixed4(c, edge);
            }
            ENDCG
        }
    }
}
