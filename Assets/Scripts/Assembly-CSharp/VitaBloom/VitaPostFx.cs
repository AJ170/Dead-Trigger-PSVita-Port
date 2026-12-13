using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// VitaPostFx: restores Dead Trigger's screen effects on the PS Vita, cheaply.
//
// * Bloom: every mission level's world camera carries Madfinger's BloomAndFlares (switched off in the shipped game,
//   its per-level settings intact). On scene load this adds VitaBloom + VitaFrameComposer to that camera with the same
//   look: BloomAndFlares' threshold and intensity, and a glow radius worked out from its blur spread and iterations.
// * Colour correction: the level's MFColorCorrectionEffectSimple offsets (image + bias) go into the composer's one pass.
//   Kane's per-shader stand-in (the global _ScreenTint added by 15 shaders) is set to zero on frames the composer
//   applies the bias, and back to the level's offsets on frames it doesn't, so the tint is never applied twice.
// * Lens flares: the scenes carry the original LensFlare components again (restored from the game's data). VitaFlareCull
//   switches off the ones outside the view, so Unity's FlareLayer only tests and draws the few that can be seen
//   (the Deus Ex port's approach).
//
// The bloom is the player's choice: the options menu's BLOOM slider (GuiOptions.bloom), 0 by default. The shipped game
// never ran BloomAndFlares or the colour correction (every level's CameraWorld has them disabled and no code enables
// them), and footage of the original shows no glow even around ulicka_night's lamps. At 0 the composer is not used at
// all: the world goes straight to the screen with Kane's shader tint, and only the lens flares remain. Above 0, High and
// Ultra graphics get the composer and the glow; Low and Medium draw as before. The debug menu's "Post FX" button cycles
// the modes below for A/B tests on the console.
public static class VitaPostFx
{
	public enum Mode
	{
		AllOn = 0,          // bloom as the BLOOM slider sets it (composer only when it is above 0) + flares
		BloomOff = 1,       // composer + colour correction + flares (glow passes skipped)
		ComposerOff = 2,    // world straight to the screen as before (shader tint) + flares
		AllOff = 3          // as ComposerOff, flares off too
	}

	public static Mode CurrentMode = Mode.AllOn;

	// The glow at the BLOOM slider's right end, as a share of the levels' own BloomAndFlares intensity: 1 = each level's
	// own settings, the bloom of the builds before the slider (the user's choice; left end = off, the default).
	public const float BloomAtFullSlider = 1f;

	// The glow of every level now (1 = the levels' own BloomAndFlares intensity)
	public static float BloomStrength
	{
		get { return Mathf.Clamp01(GuiOptions.bloom) * BloomAtFullSlider; }
	}

	// The level's colour correction as the original game did it: added to the whole world image in the composer's pass.
	// false: leave the tint to Kane's shader stand-in (_ScreenTint, 15 shaders) even when the composer runs.
	public static bool ScreenColorBias = true;

	private static readonly int ScreenTintId = Shader.PropertyToID("_ScreenTint");

	private static VitaFrameComposer s_composer;

	private static Vector4 s_levelTint;

	private static bool s_haveLevelTint;

	private static int s_tintFrame = -1;

	private static bool s_tintZeroed;

	private static bool s_tintForce;

	public static string ModeName
	{
		get
		{
			switch (CurrentMode)
			{
			case Mode.AllOn:
				return "all on";
			case Mode.BloomOff:
				return "bloom off";
			case Mode.ComposerOff:
				return "composer off";
			default:
				return "all off";
			}
		}
	}

	public static bool QualityAllows
	{
		get
		{
			DeviceInfo.Performance grade = DeviceInfo.PerformanceGrade;
			return grade == DeviceInfo.Performance.High || grade == DeviceInfo.Performance.UltraHigh || grade == DeviceInfo.Performance.Auto;
		}
	}

	public static bool ComposerWanted
	{
		get { return QualityAllows && (BloomWanted || CurrentMode == Mode.BloomOff); }
	}

	public static bool BloomWanted
	{
		get { return CurrentMode == Mode.AllOn && BloomStrength > 0f; }
	}

	public static bool FlaresWanted
	{
		get { return CurrentMode != Mode.AllOff; }
	}

	public static void CycleMode()
	{
		CurrentMode = (Mode)(((int)CurrentMode + 1) % 4);
		VitaFlareCull.ApplyFlareLayers();
		Debug.Log("VitaPostFx: mode " + ModeName);
	}

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
	private static void Install()
	{
		SceneManager.sceneLoaded += OnSceneLoaded;
		Camera.onPreCull += TintPreCull;
		Setup();
	}

	private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
	{
		Setup();
	}

	// Finds the world camera (the one with BloomAndFlares) and gives it the composer, set up from the level's own settings
	public static void Setup()
	{
		BloomAndFlares source = null;
		foreach (BloomAndFlares b in Object.FindObjectsOfType<BloomAndFlares>())
		{
			if (b.GetComponent<Camera>() != null)
			{
				source = b;
				break;
			}
		}
		VitaFlareCull.Collect();
		if (source == null)
		{
			// no world camera here (the town, menus): leave _ScreenTint to the game
			s_composer = null;
			s_haveLevelTint = false;
			return;
		}
		Camera cam = source.GetComponent<Camera>();
		VitaBloom bloom = cam.GetComponent<VitaBloom>();
		if (bloom == null)
		{
			bloom = cam.gameObject.AddComponent<VitaBloom>();
			bloom.enabled = false;
		}
		Configure(bloom, source);
		VitaFrameComposer composer = cam.GetComponent<VitaFrameComposer>();
		if (composer == null)
		{
			composer = cam.gameObject.AddComponent<VitaFrameComposer>();
		}
		composer.glowIntensity = source.bloomIntensity;
		MFColorCorrectionEffectSimple cc = cam.GetComponent<MFColorCorrectionEffectSimple>();
		s_haveLevelTint = cc != null;
		s_levelTint = cc != null ? new Vector4(cc.R_offs, cc.G_offs, cc.B_offs, 1f) : new Vector4(0f, 0f, 0f, 1f);
		composer.colorBias = cc != null ? new Vector4(cc.R_offs, cc.G_offs, cc.B_offs, 0f) : Vector4.zero;
		s_composer = composer;
		s_tintForce = true;
		Debug.Log(string.Format("VitaPostFx: '{0}' bloom threshold {1:0.###} intensity {2:0.###} radius {3:0.#} px, colour bias ({4:0.###}, {5:0.###}, {6:0.###}), {7} lens flares, quality {8}, mode {9}",
			SceneManager.GetActiveScene().name, bloom.threshold, source.bloomIntensity, bloom.radius,
			composer.colorBias.x, composer.colorBias.y, composer.colorBias.z, VitaFlareCull.Count, DeviceInfo.PerformanceGrade, ModeName));
	}

	// BloomAndFlares' glow: the image at 1/4 size, max(c - threshold, 0) / (1 - threshold) (its bright pass), blurred by
	// bloomBlurIterations rounds of a 9-tap separable blur (taps 1, 2, 3 and 7 spread texels out, weights .25 .15 .11 .075
	// .04: variance 6.45 spread^2 quarter-size texels^2 a round), added times bloomIntensity. VitaBloom's prefilter does
	// the same box and threshold with its 'intensity' as the scale, so that is set to 1 / (1 - threshold) and
	// bloomIntensity goes to the composite (where BloomAndFlares applied it, after the blur).
	public static void Configure(VitaBloom bloom, BloomAndFlares source)
	{
		float threshold = Mathf.Clamp(source.bloomThreshhold, 0f, 0.98f);
		bloom.threshold = threshold;
		bloom.intensity = 1f / (1f - threshold);
		float spread = source.sepBlurSpread * 4f; // in full-size pixels
		int rounds = Mathf.Max(1, source.bloomBlurIterations);
		float variance = 6.45f * spread * spread * rounds + 1.25f + 16f / 6f;
		bloom.radius = Mathf.Clamp(Mathf.Sqrt(variance), 2f, 40f);
		bloom.updateInterval = 1;
		bloom.lowPrecision = false;
	}

	// _ScreenTint for a frame where the composer does (zero) or does not (the level's offsets) apply the colour bias
	public static void SetShaderTint(bool composerApplies)
	{
		if (s_haveLevelTint)
		{
			Shader.SetGlobalVector(ScreenTintId, composerApplies ? new Vector4(0f, 0f, 0f, 1f) : s_levelTint);
			s_tintZeroed = composerApplies;
		}
	}

	// Kane's shader tint stands in for the colour correction only on frames the composer does not apply it
	private static void TintPreCull(Camera cam)
	{
		int frame = Time.frameCount;
		if (frame == s_tintFrame || !s_haveLevelTint)
		{
			return;
		}
		s_tintFrame = frame;
		bool zero = ScreenColorBias && s_composer != null && s_composer.Composing;
		if (zero != s_tintZeroed || s_tintForce || frame % 60 == 0)
		{
			s_tintForce = false;
			Shader.SetGlobalVector(ScreenTintId, zero ? new Vector4(0f, 0f, 0f, 1f) : s_levelTint);
			s_tintZeroed = zero;
		}
	}
}

// Keeps Unity's FlareLayer from testing and drawing lens flares that are outside the view (from the Deus Ex port's
// DXFlareCull, without its raycast batch: Unity 2017 has no RaycastCommand, and the FlareLayer still does its own
// occlusion raycast for the flares left on). Each frame, before the world camera culls: a clip-space test with a margin
// of 30% of the view on every side; flares outside are switched off, those inside back on (they fade in at their own
// fade speed, as when they come out from behind a wall). Activity and positions are re-read an eighth at a time.
public static class VitaFlareCull
{
	public static bool Enabled = true;

	private const float Margin = 0.3f;

	private const int RefreshFrames = 8;

	private class Entry
	{
		public LensFlare flare;

		public Transform transform;

		public GameObject go;

		public Vector3 position;

		public bool active;

		public bool off;
	}

	private static readonly List<Entry> s_entries = new List<Entry>();

	private static bool s_hooked;

	private static int s_frame = -1;

	private static Camera s_camera;

	private static int s_allOnUntil = -1;

	private static int s_slice;

	public static int Count
	{
		get { return s_entries.Count; }
	}

	// every LensFlare in the loaded scenes, active or not (flare groups are switched on by GameFlowInitializer)
	public static void Collect()
	{
		s_entries.Clear();
		foreach (LensFlare f in Resources.FindObjectsOfTypeAll<LensFlare>())
		{
			if (f == null || f.hideFlags != HideFlags.None || !f.gameObject.scene.IsValid())
			{
				continue;
			}
			s_entries.Add(new Entry
			{
				flare = f,
				transform = f.transform,
				go = f.gameObject,
				position = f.transform.position,
				active = f.gameObject.activeInHierarchy,
				off = !f.enabled
			});
		}
		if (!s_hooked)
		{
			s_hooked = true;
			Camera.onPreCull += PreCull;
		}
		ApplyFlareLayers();
	}

	// the debug menu's "all off" mode: the world cameras' FlareLayers off
	public static void ApplyFlareLayers()
	{
		bool on = VitaPostFx.FlaresWanted;
		foreach (BloomAndFlares b in Object.FindObjectsOfType<BloomAndFlares>())
		{
			FlareLayer layer = b.GetComponent<FlareLayer>();
			if (layer != null)
			{
				layer.enabled = on;
			}
		}
	}

	private static void AllOn()
	{
		for (int i = 0; i < s_entries.Count; i++)
		{
			Entry e = s_entries[i];
			if (e.off && e.flare != null)
			{
				e.flare.enabled = true;
				e.off = false;
			}
		}
	}

	private static void PreCull(Camera camera)
	{
		if (camera.targetTexture != null && !(camera.GetComponent<VitaFrameComposer>() != null))
		{
			return; // reflections, previews
		}
		FlareLayer layer = camera.GetComponent<FlareLayer>();
		if (layer == null || !layer.enabled)
		{
			return;
		}
		int frame = Time.frameCount;
		if (frame == s_frame)
		{
			// a second flare camera this frame (a cut-scene camera, a 3D menu view): it would see the first one's
			// choice, so everything on for a while (as in the Deus Ex port)
			if (camera != s_camera)
			{
				s_allOnUntil = frame + 30;
				AllOn();
			}
			return;
		}
		s_frame = frame;
		s_camera = camera;
		if (frame <= s_allOnUntil)
		{
			AllOn();
			return;
		}
		s_slice = (s_slice + 1) % RefreshFrames;
		Matrix4x4 vp = camera.projectionMatrix * camera.worldToCameraMatrix;
		float lim = 1f + 2f * Margin;
		for (int i = s_entries.Count - 1; i >= 0; i--)
		{
			Entry e = s_entries[i];
			if (e.flare == null)
			{
				s_entries.RemoveAt(i);
				continue;
			}
			if (i % RefreshFrames == s_slice)
			{
				e.active = e.go.activeInHierarchy;
				e.position = e.transform.position;
			}
			if (!e.active)
			{
				continue;
			}
			bool want = true;
			if (Enabled)
			{
				Vector4 clip = vp * new Vector4(e.position.x, e.position.y, e.position.z, 1f);
				want = false;
				if (clip.w > 0.01f)
				{
					float x = clip.x / clip.w, y = clip.y / clip.w;
					want = x > -lim && x < lim && y > -lim && y < lim;
				}
			}
			if (want == e.off)
			{
				e.flare.enabled = want;
				e.off = !want;
			}
		}
	}
}
