// The original game's MADFINGER/Environment/Unlit (Supports Lightmap) (2.0.2): texture x 2 x lightmap, no lighting.
// The rip pointed its 22 materials (gravel, backdrops, northpole's beams and stone, City's buildings ...) at Unity's
// Mobile/Unlit (Supports Lightmap) instead, whose DecodeLightmap() gives 2 x the square root of the lightmap on the Vita
// (UNITY_FORCE_LINEAR_READ_FOR_RGBM): those surfaces drew brighter and greyer than the rest of each level, and strecha's
// gravel clipped into bloom specks. As in the other level shaders the lightmap is read raw, DT_LIGHTMAP_SCALE
// (DTLightmap.cginc) sets the brightness, and Kane's _ScreenTint is added after fog.
Shader "MADFINGER/Environment/Unlit (Supports Lightmap)"
{
	Properties
	{
		_MainTex ("Base (RGB)", 2D) = "white" {}
	}

	SubShader
	{
		Tags { "RenderType" = "Opaque" }
		LOD 100

		Pass
		{
			CGPROGRAM
			#include "DTLightmap.cginc"
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_fog
			#include "UnityCG.cginc"

			sampler2D _MainTex;
			float4 _MainTex_ST;
			half4 _ScreenTint;

			struct appdata
			{
				float4 vertex : POSITION;
				float2 uv : TEXCOORD0;
				float2 uv1 : TEXCOORD1;
			};

			struct v2f
			{
				float4 pos : SV_POSITION;
				float2 uv : TEXCOORD0;
				float2 uv1 : TEXCOORD1;
				UNITY_FOG_COORDS(2)
			};

			v2f vert(appdata v)
			{
				v2f o;
				o.pos = UnityObjectToClipPos(v.vertex);
				o.uv = TRANSFORM_TEX(v.uv, _MainTex);
				o.uv1 = v.uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
				UNITY_TRANSFER_FOG(o, o.pos);
				return o;
			}

			half4 frag(v2f i) : SV_Target
			{
				half4 c = tex2D(_MainTex, i.uv);
				c.rgb *= DT_LIGHTMAP_SCALE * UNITY_SAMPLE_TEX2D(unity_Lightmap, i.uv1).rgb;
				UNITY_APPLY_FOG(i.fogCoord, c);
				c.rgb += _ScreenTint.rgb;
				return c;
			}
			ENDCG
		}
	}

	Fallback Off
}
