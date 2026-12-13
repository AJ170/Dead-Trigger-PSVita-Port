// VitaFrameComposite: the one full-screen pass of VitaFrameComposer (Dead Trigger).
//   image (the 3D camera's own texture, at its render scale) + glow * _GlowIntensity + _ColorBias
// _ColorBias is the level's original screen colour correction (MFColorCorrectionEffectSimple: image + bias), which
// costs nothing here because this pass reads every pixel anyway. Two texture reads a pixel, both at coordinates made in
// the vertex shader (no dependent reads on the Vita's SGX543), no blending, no discard.
//
// Pass 0: drawn by a command buffer at the start of the overlay camera (the weapon camera), as a quad whose vertices are
//         already in clip space (-1..1). _ProjectionParams.x is -1 when that camera draws into a flipped target (a render
//         texture on Direct3D-like platforms, the editor's game view) and 1 on the screen, so the image lands the right
//         way up on both without knowing which it is.
// Pass 1: the same through Graphics.Blit (used when there is no overlay camera this frame).
Shader "Hidden/VitaFrameComposite"
{
	Properties
	{
		_MainTex ("", 2D) = "black" {}
		_BloomTex ("", 2D) = "black" {}
	}

	CGINCLUDE
	#include "UnityCG.cginc"

	sampler2D _MainTex;
	float4 _MainTex_TexelSize;
	sampler2D _BloomTex;
	half _GlowIntensity;
	half4 _ColorBias;

	struct appdata
	{
		float4 vertex : POSITION;
		float2 texcoord : TEXCOORD0;
	};

	struct v2f
	{
		float4 pos : SV_POSITION;
		float2 uv : TEXCOORD0;
	};

	v2f vertQuad(appdata v)
	{
		v2f o;
		o.pos = float4(v.vertex.x, v.vertex.y * _ProjectionParams.x, 0.5, 1.0);
		o.uv = v.texcoord;
		return o;
	}

	struct v2f2
	{
		float4 pos : SV_POSITION;
		float2 uv0 : TEXCOORD0;
		float2 uv1 : TEXCOORD1;
	};

	v2f2 vertBlit(appdata v)
	{
		v2f2 o;
		o.pos = UnityObjectToClipPos(v.vertex);
		o.uv0 = v.texcoord;
		o.uv1 = v.texcoord;
		#if UNITY_UV_STARTS_AT_TOP
		if (_MainTex_TexelSize.y < 0)
			o.uv1.y = 1.0 - o.uv1.y;
		#endif
		return o;
	}

	half4 fragQuad(v2f i) : SV_Target
	{
		return tex2D(_MainTex, i.uv) + tex2D(_BloomTex, i.uv) * _GlowIntensity + _ColorBias;
	}

	half4 fragBlit(v2f2 i) : SV_Target
	{
		return tex2D(_MainTex, i.uv0) + tex2D(_BloomTex, i.uv1) * _GlowIntensity + _ColorBias;
	}
	ENDCG

	SubShader
	{
		ZTest Always Cull Off ZWrite Off

		Pass
		{
			CGPROGRAM
			#pragma vertex vertQuad
			#pragma fragment fragQuad
			ENDCG
		}

		Pass
		{
			CGPROGRAM
			#pragma vertex vertBlit
			#pragma fragment fragBlit
			ENDCG
		}
	}

	Fallback Off
}
