using UnityEngine;

// VitaBloom: bloom for the PS Vita (and any other weak GPU). A drop-in for Unity's FastBloom / BloomOptimized with the
// same threshold and intensity; the blur is set by its size in screen pixels (VitaBloomConvert works it out from the old
// component's blur size and iterations). See README.md.
//
// Per frame at 960 x 544: one full-size pass (image + glow, 2 texture taps a pixel) and 3-5 passes at 1/4 size or less
// (about 0.3 taps per screen pixel in all). FastBloom at the same settings: 2 full-size passes plus 4 blur passes of 7
// dependent taps. The full-size pass is the floor for any post effect on the Vita: with VitaBloom as the camera's only
// image effect, the bloom itself costs about what the copy to the screen would.
//
// E-Files: copied from the KF Calamity port; added UpdateGlowPostProcessing, the glow of the post-processing stack's
// Bloom (its clamp, soft knee, diffusion and pyramid that adds every level) made VitaBloom's way, which
// VitaFrameComposer folds into the stack's uber pass. The shader sits in Resources (VitaBloom.shader).
//
// Dead Trigger: copied unchanged from the E-Files port. The game has no post-processing stack, so only UpdateGlow is
// used (UpdateGlowPostProcessing and shader passes 4-5 are unused here). VitaPostFx sets it up from each level's
// original BloomAndFlares settings, and VitaFrameComposer draws the glow in its composite pass.
[ExecuteInEditMode]
[RequireComponent(typeof(Camera))]
[AddComponentMenu("Image Effects/Vita Bloom")]
public class VitaBloom : MonoBehaviour
{
	private const int PassPrefilter = 0;

	private const int PassDown = 1;

	private const int PassUp = 2;

	private const int PassComposite = 3;

	private const int PassPrefilterPP = 4;

	private const int PassUpAdd = 5;

	private const int MaxLevels = 4;

	[Tooltip("Brightness (0-1 per channel) below which nothing glows")]
	[Range(0f, 1.5f)]
	public float threshold = 0.25f;

	[Range(0f, 2.5f)]
	public float intensity = 0.75f;

	[Tooltip("How far the glow spreads, in pixels of the full-size image (its standard deviation)")]
	[Range(2f, 40f)]
	public float radius = 7.5f;

	[Tooltip("Recompute the glow every Nth frame and reuse it in between (1 = every frame). The composite still runs every frame; glows on moving things trail by up to N-1 frames.")]
	[Range(1, 4)]
	public int updateInterval = 1;

	[Tooltip("Keep the glow in 16-bit (RGB565) textures: half the memory traffic of the small passes; faint glows may band")]
	public bool lowPrecision;

	public Shader shader;

	private Material m_material;

	private RenderTexture m_glow;

	private int m_frame;

	// set by VitaFrameComposer, which turns this component off (so Unity doesn't route the camera through an extra
	// off-screen copy) and calls UpdateGlow and the composite itself; keeps the material and glow while off
	[System.NonSerialized]
	public bool driven;

	public const int CompositePass = PassComposite;

	// the composite material (image + _BloomTex), once UpdateGlow has run
	public Material CompositeMaterial
	{
		get { return m_material; }
	}

	private void OnEnable()
	{
		if (shader == null)
		{
			shader = LoadShader();
		}
	}

	public static Shader LoadShader()
	{
		Shader s = Resources.Load<Shader>("VitaBloom");
		return s != null ? s : Shader.Find("Hidden/VitaBloom");
	}

	private void OnDisable()
	{
		if (!driven)
		{
			ReleaseAll();
		}
	}

	public void ReleaseAll()
	{
		if (m_material != null)
		{
			DestroyImmediate(m_material);
			m_material = null;
		}
		ReleaseGlow();
	}

	private void ReleaseGlow()
	{
		if (m_glow != null)
		{
			m_glow.Release();
			DestroyImmediate(m_glow);
			m_glow = null;
		}
	}

	private bool Ready()
	{
		if (m_material != null)
		{
			return true;
		}
		if (shader == null || !shader.isSupported)
		{
			return false;
		}
		m_material = new Material(shader);
		m_material.hideFlags = HideFlags.HideAndDontSave;
		return true;
	}

	public void OnRenderImage(RenderTexture source, RenderTexture destination)
	{
		if (!UpdateGlow(source, 1f))
		{
			Graphics.Blit(source, destination);
			return;
		}
		Graphics.Blit(source, destination, m_material, PassComposite);
	}

	// Brings the glow up to date for this frame's image and sets it on CompositeMaterial; false when there is no bloom
	// (then copy the image as it is). sourceScale: the image's size against the screen's (VitaFrameComposer's render
	// scale), so the glow keeps its size on screen.
	public bool UpdateGlow(RenderTexture source, float sourceScale)
	{
		if (intensity <= 0f || !Ready())
		{
			return false;
		}
		int w = Mathf.Max(1, source.width / 4), h = Mathf.Max(1, source.height / 4);
		RenderTextureFormat format = (lowPrecision && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB565)) ? RenderTextureFormat.RGB565 : source.format;
		bool fresh = false;
		if (m_glow == null || m_glow.width != w || m_glow.height != h || m_glow.format != format)
		{
			ReleaseGlow();
			m_glow = new RenderTexture(w, h, 0, format);
			m_glow.hideFlags = HideFlags.HideAndDontSave;
			m_glow.filterMode = FilterMode.Bilinear;
			m_glow.wrapMode = TextureWrapMode.Clamp;
			m_glow.name = "VitaBloom glow";
			fresh = true;
		}
		if (fresh || updateInterval <= 1 || m_frame % updateInterval == 0 || !m_glow.IsCreated())
		{
			RenderGlow(source, w, h, format, radius * sourceScale);
		}
		m_frame++;
		m_material.SetTexture("_BloomTex", m_glow);
		return true;
	}

	private void RenderGlow(RenderTexture source, int w, int h, RenderTextureFormat format, float pixels)
	{
		int levels;
		float offset;
		Plan(pixels, out levels, out offset);
		// levels below 1/4 size would be under 2 pixels across
		while (levels > 0 && ((w >> levels) < 2 || (h >> levels) < 2))
		{
			levels--;
		}
		source.filterMode = FilterMode.Bilinear;
		m_material.SetVector("_Params", new Vector4(threshold, intensity, 0f, 0f));
		m_material.SetFloat("_Offset", offset);
		// level[k] is 1/4 size halved k times; the last pass (an up pass, or the one same-size pass) writes the glow
		// (one array kept, not one a frame)
		if (m_level == null || m_level.Length < levels + 1)
		{
			m_level = new RenderTexture[levels + 1];
		}
		RenderTexture[] level = m_level;
		level[0] = Temp(w, h, format);
		Graphics.Blit(source, level[0], m_material, PassPrefilter);
		for (int k = 1; k <= levels; k++)
		{
			level[k] = Temp(w >> k, h >> k, format);
			Graphics.Blit(level[k - 1], level[k], m_material, PassDown);
		}
		if (levels == 0)
		{
			Graphics.Blit(level[0], m_glow, m_material, PassUp);
		}
		for (int k = levels; k >= 1; k--)
		{
			Graphics.Blit(level[k], k == 1 ? m_glow : level[k - 1], m_material, PassUp);
		}
		for (int k = 0; k <= levels; k++)
		{
			RenderTexture.ReleaseTemporary(level[k]);
			level[k] = null;
		}
	}

	private RenderTexture[] m_level;

	// The glow of the post-processing stack's Bloom (com.unity.postprocessing 2.1.7, fast mode) for this frame's image, in
	// m_glow (1/4 of the source); returns it, or null without one. The stack's arguments: threshold, softKnee and clamp as
	// set (gamma), diffusion, and the screen size the stack would have run at (its level count follows the screen, so the
	// glow keeps its size on screen whatever the source's scale). The composite multiplies the glow by the stack's
	// intensity and colour, and by glowScale.
	//
	// The stack: a pyramid from 1/2 size down, `iterations` levels, each prefiltered or 4-tap downsampled, then back up
	// adding every level (sampleScale spreading the 4-tap upsample), read with a 4-tap upsample in the uber pass. Here:
	// the same from 1/4 size (the 1/2-size level, the pyramid's sharpest, is counted into the 1/4 one: same energy, a
	// slightly softer core), the uber reads it with one bilinear tap. At 960 x 544 with E-Files' diffusion 5.34: 3 passes
	// at 1/4, 1/8, 1/16 and 2 up passes, against the stack's 4 + 3 passes from 1/2 size and a 4-tap read.
	public RenderTexture UpdateGlowPostProcessing(RenderTexture source, float threshold, float softKnee, float clamp, float diffusion,
		int screenWidth, int screenHeight, out float glowScale)
	{
		glowScale = 1f;
		if (!Ready())
		{
			return null;
		}
		int w = Mathf.Max(1, source.width / 4), h = Mathf.Max(1, source.height / 4);
		RenderTextureFormat format = (lowPrecision && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB565)) ? RenderTextureFormat.RGB565 : source.format;
		if (m_glow == null || m_glow.width != w || m_glow.height != h || m_glow.format != format)
		{
			ReleaseGlow();
			m_glow = new RenderTexture(w, h, 0, format);
			m_glow.hideFlags = HideFlags.HideAndDontSave;
			m_glow.filterMode = FilterMode.Bilinear;
			m_glow.wrapMode = TextureWrapMode.Clamp;
			m_glow.name = "VitaBloom glow";
		}
		bool due = updateInterval <= 1 || m_frame % updateInterval == 0 || !m_glow.IsCreated();
		m_frame++;
		// the stack's level count and upsample spread (BloomRenderer.Render)
		int s = Mathf.Max(screenWidth / 2, screenHeight / 2);
		float logs = Mathf.Log(s, 2f) + Mathf.Min(diffusion, 10f) - 10f;
		int logsI = Mathf.FloorToInt(logs);
		int iterations = Mathf.Clamp(logsI, 1, 16);
		float sampleScale = 0.5f + logs - logsI;
		// levels here: the stack's without its 1/2-size one (at least the 1/4 one), each at least 2 pixels across
		int levels = Mathf.Max(1, iterations - 1);
		while (levels > 1 && ((w >> (levels - 1)) < 2 || (h >> (levels - 1)) < 2))
		{
			levels--;
		}
		// the 1/4 level stands for every stack level not kept here (the 1/2 one, and any too small)
		float firstWeight = iterations - (levels - 1);
		if (levels == 1)
		{
			glowScale = firstWeight;
		}
		if (!due)
		{
			return m_glow;
		}
		float lthresh = Mathf.GammaToLinearSpace(threshold);
		float knee = lthresh * softKnee + 1e-5f;
		source.filterMode = FilterMode.Bilinear;
		m_material.SetVector("_PPThreshold", new Vector4(lthresh, lthresh - knee, knee * 2f, 0.25f / knee));
		m_material.SetFloat("_PPClamp", Mathf.GammaToLinearSpace(clamp));
		m_material.SetFloat("_Offset", sampleScale * 0.5f);
		if (levels == 1)
		{
			Graphics.Blit(source, m_glow, m_material, PassPrefilterPP);
			return m_glow;
		}
		if (m_level == null || m_level.Length < levels)
		{
			m_level = new RenderTexture[levels];
		}
		RenderTexture[] level = m_level;
		level[0] = Temp(w, h, format);
		Graphics.Blit(source, level[0], m_material, PassPrefilterPP);
		for (int k = 1; k < levels; k++)
		{
			level[k] = Temp(w >> k, h >> k, format);
			Graphics.Blit(level[k - 1], level[k], m_material, PassDown);
		}
		// up: level k-1 += upsampled level k, from the smallest; the last into the glow (level 0 weighted)
		for (int k = levels - 1; k >= 1; k--)
		{
			m_material.SetTexture("_BloomTex", level[k - 1]);
			m_material.SetFloat("_Accum", k == 1 ? firstWeight : 1f);
			if (k == 1)
			{
				Graphics.Blit(level[k], m_glow, m_material, PassUpAdd);
			}
			else
			{
				RenderTexture up = Temp(w >> (k - 1), h >> (k - 1), format);
				Graphics.Blit(level[k], up, m_material, PassUpAdd);
				RenderTexture.ReleaseTemporary(level[k - 1]);
				level[k - 1] = up;
			}
		}
		for (int k = 0; k < levels; k++)
		{
			if (level[k] != null)
			{
				RenderTexture.ReleaseTemporary(level[k]);
				level[k] = null;
			}
		}
		return m_glow;
	}

	private static RenderTexture Temp(int w, int h, RenderTextureFormat format)
	{
		RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, format);
		rt.filterMode = FilterMode.Bilinear;
		rt.wrapMode = TextureWrapMode.Clamp;
		return rt;
	}

	// Levels below 1/4 size and the up passes' tap offset (in source texels) for a glow of the given standard deviation in
	// full-size pixels. Each pass's spread, as a variance on one axis in full-size pixels squared: the prefilter's 4 x 4 box
	// 1.25; a down pass from texels t pixels wide 1.25 t^2; an up pass from texels t wide t^2 (offset^2 + 1/6), the 1/6 being
	// bilinear filtering; the composite's bilinear upsizing from 1/4, 16/6. The fewest levels whose offset is at most 1.5.
	public static void Plan(float radius, out int levels, out float offset)
	{
		float target = radius * radius;
		for (levels = 0; levels <= MaxLevels; levels++)
		{
			float fixedVar = 1.25f + 16f / 6f;
			float upSquares = 0f;
			if (levels == 0)
			{
				upSquares = 16f; // one same-size pass at 1/4
			}
			for (int k = 1; k <= levels; k++)
			{
				float down = 4f * (1 << (k - 1));
				fixedVar += 1.25f * down * down;
				float up = 4f * (1 << k);
				upSquares += up * up;
			}
			float rest = target - fixedVar - upSquares / 6f;
			offset = rest <= 0f ? 0f : Mathf.Sqrt(rest / upSquares);
			if (offset <= 1.5f || levels == MaxLevels)
			{
				return;
			}
		}
		levels = MaxLevels;
		offset = 1.5f;
	}

	// Standard deviation in full-size pixels of FastBloom / BloomOptimized's glow (Unity's Standard Assets): 7-tap
	// Gaussian blurs (variance 1.517 taps^2) each iteration i (from 0) with taps (blurSize * scale + i) texels apart, at
	// 1/4 size (resolution Low, scale 0.5) or 1/2 size (High, scale 1), plus its 4-tap downsizing and bilinear upsizing.
	public static float RadiusFromFastBloom(float blurSize, int iterations, bool highResolution)
	{
		float texel = highResolution ? 2f : 4f;
		float scale = highResolution ? 1f : 0.5f;
		float variance = 0f;
		for (int i = 0; i < Mathf.Max(1, iterations); i++)
		{
			float step = blurSize * scale + i;
			variance += 1.517f * step * step;
		}
		variance = variance * texel * texel + 0.3f + texel * texel / 6f;
		return Mathf.Sqrt(variance);
	}
}
