Shader "Vita/Environment/Unlit Transparent with Lightmap" {
    Properties{
        _MainTex("Base Texture (RGB)", 2D) = "white" {}
    }

        SubShader{
            Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "true" }
            LOD 100
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha

            Pass {
                CGPROGRAM
                #include "DTLightmap.cginc"
                #pragma vertex vert
                #pragma fragment frag
                #pragma target 3.0

                #pragma multi_compile_fog
                #include "UnityCG.cginc"

                sampler2D _MainTex;
                float4 _MainTex_ST;

                struct appdata {
                    float4 vertex : POSITION;
                    float2 uv : TEXCOORD0;
                    float2 uv1 : TEXCOORD1;
                };

                struct v2f {
                    float4 pos : SV_POSITION;
                    float2 uv : TEXCOORD0;
                    float2 uv1 : TEXCOORD1;
                    UNITY_FOG_COORDS(4)
                };

                v2f vert(appdata v) {
                    v2f o;
                    o.pos = UnityObjectToClipPos(v.vertex);
                    o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                    o.uv1 = v.uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
                    UNITY_TRANSFER_FOG(o, o.pos);
                    return o;
                }

                half4 frag(v2f i) : SV_Target {
                    // Sample base texture
                    half4 color = tex2D(_MainTex, i.uv);

                    // Sample and decode lightmap
                    // The levels' lightmaps are the original game's, read raw: DecodeLightmap() takes a square root on the Vita
                    // (UNITY_FORCE_LINEAR_READ_FOR_RGBM), which turned orange beige. DT_LIGHTMAP_SCALE (DTLightmap.cginc) sets the brightness.
                    half3 lightmap = UNITY_SAMPLE_TEX2D(unity_Lightmap, i.uv1).rgb;

                    // Apply lightmap with 2x multiplier
                    color.rgb *= (DT_LIGHTMAP_SCALE * lightmap);
                    UNITY_APPLY_FOG(i.fogCoord, color);
                    return color;
                }
                ENDCG
            }
    }

        Fallback "Transparent/VertexLit"
}