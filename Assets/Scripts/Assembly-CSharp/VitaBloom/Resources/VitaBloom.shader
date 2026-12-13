// VitaBloom: a bloom cheap enough for the PS Vita (see README.md). Passes:
//   0 prefilter: full size -> 1/4, a 4 x 4 box in 4 bilinear taps, each tap max(c - threshold, 0), times intensity
//   1 down:      halves the size, a 4 x 4 box of the source in 4 bilinear taps
//   2 up:        doubles the size (or keeps it), 4 bilinear taps _Offset source texels apart on the diagonals
//   3 composite: image + glow (the only full-size pass; 2 taps)
//   4 prefilter in the post-processing stack's terms (E-Files): full size -> 1/4, the same 4 x 4 box, then the
//     stack's Bloom clamp and soft-knee threshold (QuadraticThreshold), no intensity (the composite applies it)
//   5 up + add (E-Files): the up pass, plus _BloomTex (the level of the target's size) times _Accum: the stack's
//     pyramid adds every level on the way up
// Every texture coordinate is made in the vertex shader: the Vita's GPU (SGX543) samples those without the stall that
// coordinates computed in the fragment shader ("dependent reads", as in Unity's FastBloom blur) cost.
Shader "Hidden/VitaBloom"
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
	half4 _Params; // x threshold, y intensity
	float _Offset;
	half4 _PPThreshold; // x threshold, y threshold - knee, z 2 knee, w 0.25 / knee (linear)
	half _PPClamp;
	half _Accum;

	struct appdata
	{
		float4 vertex : POSITION;
		float2 texcoord : TEXCOORD0;
	};

	struct v2f4
	{
		float4 pos : SV_POSITION;
		float2 uv0 : TEXCOORD0;
		float2 uv1 : TEXCOORD1;
		float2 uv2 : TEXCOORD2;
		float2 uv3 : TEXCOORD3;
	};

	struct v2f2
	{
		float4 pos : SV_POSITION;
		float2 uv0 : TEXCOORD0;
		float2 uv1 : TEXCOORD1;
	};

	v2f4 vertTaps(float4 vertex, float2 uv, float2 d)
	{
		v2f4 o;
		o.pos = UnityObjectToClipPos(vertex);
		o.uv0 = uv + float2(-d.x, -d.y);
		o.uv1 = uv + float2( d.x, -d.y);
		o.uv2 = uv + float2(-d.x,  d.y);
		o.uv3 = uv + float2( d.x,  d.y);
		return o;
	}

	// 4 taps one source texel from the middle on both axes: each bilinear tap averages 2 x 2 texels, so a 4 x 4 box
	v2f4 vertBox(appdata v)
	{
		return vertTaps(v.vertex, v.texcoord, _MainTex_TexelSize.xy);
	}

	v2f4 vertUp(appdata v)
	{
		return vertTaps(v.vertex, v.texcoord, _MainTex_TexelSize.xy * _Offset);
	}

	half4 sum4(v2f4 i)
	{
		return (tex2D(_MainTex, i.uv0) + tex2D(_MainTex, i.uv1) + tex2D(_MainTex, i.uv2) + tex2D(_MainTex, i.uv3)) * 0.25h;
	}

	// The threshold is taken on each tap (a 2 x 2 average) before the 4 are averaged, not on the 4 x 4 average (E-Files'
	// version). Averaged first, a block that the edge of a bright light only partly covered stayed under the threshold
	// and got no glow until nearly covered, then all of it: the glow's edge moved in 4-pixel steps, a crawling saw
	// tooth while walking (Dead Trigger's strecha, threshold 0.9 at intensity 5). Measured on the levels' pictures moved
	// by quarter pixels: the glow's jitter 48-82% of before, its amount 1-8% more. Same 4 reads.
	half4 fragPrefilter(v2f4 i) : SV_Target
	{
		half4 t = _Params.xxxx;
		half4 s = max(tex2D(_MainTex, i.uv0) - t, 0.0h) + max(tex2D(_MainTex, i.uv1) - t, 0.0h)
			+ max(tex2D(_MainTex, i.uv2) - t, 0.0h) + max(tex2D(_MainTex, i.uv3) - t, 0.0h);
		return s * (0.25h * _Params.y);
	}

	half4 fragBlur(v2f4 i) : SV_Target
	{
		return sum4(i);
	}

	half4 fragPrefilterPP(v2f4 i) : SV_Target
	{
		half4 c = min(sum4(i), _PPClamp);
		half br = max(max(c.r, c.g), c.b);
		half rq = clamp(br - _PPThreshold.y, 0.0h, _PPThreshold.z);
		rq = _PPThreshold.w * rq * rq;
		return c * (max(rq, br - _PPThreshold.x) / max(br, 1e-4h));
	}

	struct v2f5
	{
		float4 pos : SV_POSITION;
		float2 uv0 : TEXCOORD0;
		float2 uv1 : TEXCOORD1;
		float2 uv2 : TEXCOORD2;
		float2 uv3 : TEXCOORD3;
		float2 uvAdd : TEXCOORD4;
	};

	v2f5 vertUpAdd(appdata v)
	{
		v2f4 t = vertUp(v);
		v2f5 o;
		o.pos = t.pos;
		o.uv0 = t.uv0;
		o.uv1 = t.uv1;
		o.uv2 = t.uv2;
		o.uv3 = t.uv3;
		o.uvAdd = v.texcoord;
		return o;
	}

	half4 fragUpAdd(v2f5 i) : SV_Target
	{
		half4 s = (tex2D(_MainTex, i.uv0) + tex2D(_MainTex, i.uv1) + tex2D(_MainTex, i.uv2) + tex2D(_MainTex, i.uv3)) * 0.25h;
		return s + tex2D(_BloomTex, i.uvAdd) * _Accum;
	}

	v2f2 vertComposite(appdata v)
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

	half4 fragComposite(v2f2 i) : SV_Target
	{
		return tex2D(_MainTex, i.uv0) + tex2D(_BloomTex, i.uv1);
	}
	ENDCG

	SubShader
	{
		ZTest Always Cull Off ZWrite Off

		Pass
		{
			CGPROGRAM
			#pragma vertex vertBox
			#pragma fragment fragPrefilter
			ENDCG
		}

		Pass
		{
			CGPROGRAM
			#pragma vertex vertBox
			#pragma fragment fragBlur
			ENDCG
		}

		Pass
		{
			CGPROGRAM
			#pragma vertex vertUp
			#pragma fragment fragBlur
			ENDCG
		}

		Pass
		{
			CGPROGRAM
			#pragma vertex vertComposite
			#pragma fragment fragComposite
			ENDCG
		}

		Pass
		{
			CGPROGRAM
			#pragma vertex vertBox
			#pragma fragment fragPrefilterPP
			ENDCG
		}

		Pass
		{
			CGPROGRAM
			#pragma vertex vertUpAdd
			#pragma fragment fragUpAdd
			ENDCG
		}
	}

	Fallback Off
}
