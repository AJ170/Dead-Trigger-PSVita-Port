using UnityEngine;
using UnityEngine.Rendering;

// VitaFrameComposer (Dead Trigger): draws the world camera at a lower resolution into its own texture and puts it on the
// screen, with its VitaBloom glow and the level's colour correction, in ONE full-screen pass at the start of the camera
// that draws over it (the weapon camera). Adapted from the KF Calamity port's composer (same idea, see VitaBloom's
// README in that project and E-Files).
//
// Why: the PS Vita's GPU draws in tiles, and every separate pass over the screen stores the whole frame to memory and
// reads it back. A world camera with bloom and colour correction as image effects writes the screen once per effect. Here
// the world renders into its own texture (renderScale of the screen: 0.9 shades 19% fewer pixels), the glow is made from
// that at 1/4 size, and image + glow + colour bias are drawn by a command buffer at the start of the weapon camera's own
// pass: the screen is written once, and the stretch back to full size is free (the composite samples bilinearly). The
// weapon and the HUD stay at full resolution.
//
// The camera's targetTexture is only set while it renders (OnPreCull to OnPostRender), so ScreenPointToRay,
// WorldToScreenPoint and the like still work in screen pixels. The world camera's own image effects (explosion and
// slow-motion ripples, the Ultra rain refraction) still run: Unity hands them this texture as their destination.
// With no overlay camera this frame the image goes to the screen straight after the world camera, as a pass of its own
// (Dead Trigger always has its HUD camera above the world camera, so that is rare).
[RequireComponent(typeof(Camera))]
[AddComponentMenu("Image Effects/Vita Frame Composer")]
public class VitaFrameComposer : MonoBehaviour
{
	[Tooltip("Size of the 3D image against the screen (0.9 = 90%: 19% fewer pixels to shade). The weapon and HUD stay full size. 1 = pixel-identical to drawing straight to the screen.")]
	[Range(0.5f, 1f)]
	public float renderScale = 0.9f;

	[Tooltip("Give the 3D image the same MSAA as the screen (QualitySettings.antiAliasing) when the camera allows MSAA")]
	public bool msaa = true;

	[Tooltip("Camera drawn over this one. Found when empty: the next enabled full-screen camera above this one that renders to the screen and does not clear colour.")]
	public Camera overlay;

	[Tooltip("Multiplies the glow in the composite (BloomAndFlares' bloomIntensity)")]
	public float glowIntensity = 1f;

	[Tooltip("Added to the image in the composite (the level's MFColorCorrectionEffectSimple offsets)")]
	public Vector4 colorBias = Vector4.zero;

	// tests: where "the screen" is (null = the screen), and its size (0 = Screen's)
	public static RenderTexture TestScreenTarget;

	public static int TestScreenWidth, TestScreenHeight;

	private static readonly int MainTexId = Shader.PropertyToID("_MainTex");

	private static readonly int BloomTexId = Shader.PropertyToID("_BloomTex");

	private static readonly int GlowIntensityId = Shader.PropertyToID("_GlowIntensity");

	private static readonly int ColorBiasId = Shader.PropertyToID("_ColorBias");

	private const int PassQuad = 0;

	private const int PassBlit = 1;

	private static Mesh s_quad;

	private static Camera[] s_cameras = new Camera[16];

	private Camera m_camera;

	private VitaBloom m_bloom;

	private bool m_bloomOn = true;

	private Material m_material;

	private RenderTexture m_scene;

	private bool m_sceneFailed;

	private CommandBuffer m_commands;

	private Camera m_commandsOn;

	private bool m_rendering;

	private bool m_pending;

	private bool m_inRenderTo;

	private int m_renderedFrame = -1;

	private static int ScreenWidth
	{
		get { return TestScreenWidth > 0 ? TestScreenWidth : Screen.width; }
	}

	private static int ScreenHeight
	{
		get { return TestScreenHeight > 0 ? TestScreenHeight : Screen.height; }
	}

	public RenderTexture SceneTexture
	{
		get { return m_scene; }
	}

	// Bloom on or off (the VitaBloom component itself stays disabled: the composer calls it)
	public bool BloomOn
	{
		get { return m_bloomOn; }
		set { m_bloomOn = value; }
	}

	// True on frames the world went through the composer (so the colour bias is applied here, not by the shaders)
	public bool ComposedThisFrame
	{
		get { return m_renderedFrame == Time.frameCount; }
	}

	// The composer will take this camera's next frame (wanted, and able to)
	public bool Composing
	{
		get { return isActiveAndEnabled && Wanted && m_material != null && !m_sceneFailed; }
	}

	public static bool Wanted
	{
		get { return VitaPostFx.ComposerWanted; }
	}

	private void OnEnable()
	{
		Init();
		m_commands = new CommandBuffer { name = "VitaFrameComposer" };
		Camera.onPreCull += OverlayPreCull;
	}

	// camera, glow and composite material (also from RenderTo, which previews call in edit mode)
	private bool Init()
	{
		if (m_camera == null)
		{
			m_camera = GetComponent<Camera>();
		}
		if (m_bloom == null)
		{
			m_bloom = GetComponent<VitaBloom>();
		}
		if (m_bloom != null)
		{
			m_bloom.driven = true;
			m_bloom.enabled = false;
		}
		if (m_material == null)
		{
			Shader shader = Resources.Load<Shader>("VitaFrameComposite");
			if (shader == null)
			{
				shader = Shader.Find("Hidden/VitaFrameComposite");
			}
			if (shader != null && shader.isSupported)
			{
				m_material = new Material(shader);
				m_material.hideFlags = HideFlags.HideAndDontSave;
			}
			else
			{
				Debug.LogError("VitaFrameComposer: Hidden/VitaFrameComposite missing or unsupported; drawing straight to the screen.");
			}
		}
		return m_material != null;
	}

	private void OnDisable()
	{
		Camera.onPreCull -= OverlayPreCull;
		Detach();
		if (m_camera != null && m_camera.targetTexture == m_scene && m_scene != null)
		{
			m_camera.targetTexture = null;
		}
		ReleaseScene();
		if (m_bloom != null)
		{
			m_bloom.driven = false;
			m_bloom.ReleaseAll();
		}
		if (m_commands != null)
		{
			m_commands.Release();
			m_commands = null;
		}
		m_rendering = false;
	}

	private void OnDestroy()
	{
		if (m_material != null)
		{
			Destroy(m_material);
			m_material = null;
		}
	}

	// Another camera is about to render, so this one is finished, its own image effects included (OnPostRender comes
	// before OnRenderImage, so the image is only final now): give the camera its screen target back, and when this is
	// the overlay, make the glow from the final image and record the composite at the start of its pass.
	// If the overlay draws on a frame this camera didn't go through the composer (turned off, or drawing straight to
	// the screen), its command buffer is emptied, so no stale image goes over the screen.
	private void OverlayPreCull(Camera c)
	{
		// cameras into textures (reflections, possibly rendered in the middle of this one) and cameras drawn before
		// this one say nothing about it being finished
		if (c == m_camera || c.targetTexture != null || c.depth <= m_camera.depth)
		{
			return;
		}
		if (m_rendering)
		{
			m_rendering = false;
			if (m_camera.targetTexture == m_scene)
			{
				m_camera.targetTexture = null;
			}
			m_pending = true;
		}
		if (m_pending && m_renderedFrame == Time.frameCount && m_scene != null && c == FindOverlay())
		{
			m_pending = false;
			PrepareMaterial((float)m_scene.width / ScreenWidth);
			m_commands.Clear();
			m_commands.DrawMesh(Quad, Matrix4x4.identity, m_material, 0, PassQuad);
			if (m_commandsOn != c)
			{
				Detach();
				c.AddCommandBuffer(CameraEvent.BeforeForwardOpaque, m_commands);
				m_commandsOn = c;
			}
			return;
		}
		if (c == m_commandsOn && m_renderedFrame != Time.frameCount && m_commands != null)
		{
			m_commands.Clear();
		}
	}

	private void OnPreCull()
	{
		if (m_inRenderTo || (m_camera.targetTexture != null && m_camera.targetTexture != m_scene))
		{
			// someone renders this camera into a texture of theirs (a screenshot): leave it
			return;
		}
		if (!Wanted || m_material == null || m_sceneFailed)
		{
			if (m_camera.targetTexture == m_scene && m_scene != null)
			{
				m_camera.targetTexture = null;
			}
			m_rendering = false;
			// not in use (Low/Medium graphics, or switched off): give the texture's video memory back
			ReleaseScene();
			return;
		}
		if (!EnsureScene(Mathf.Max(16, Mathf.RoundToInt(ScreenWidth * renderScale)), Mathf.Max(16, Mathf.RoundToInt(ScreenHeight * renderScale))))
		{
			return;
		}
		m_camera.targetTexture = m_scene;
		m_rendering = true;
		m_pending = false;
		m_renderedFrame = Time.frameCount;
	}

	// With an overlay camera to come, everything happens in its pre-cull (OverlayPreCull). Without one this frame the
	// image goes to the screen here, as a pass of its own (rare: Dead Trigger always has its HUD camera; this runs before
	// the camera's own image effects, so on such frames they are left out of the glow and the copy).
	private void OnPostRender()
	{
		if (!m_rendering)
		{
			return;
		}
		if (FindOverlay() != null && TestScreenTarget == null)
		{
			return;
		}
		m_rendering = false;
		m_camera.targetTexture = null;
		Detach();
		PrepareMaterial((float)m_scene.width / ScreenWidth);
		Graphics.Blit(m_scene, TestScreenTarget, m_material, PassBlit);
	}

	// glow up to date, and the composite's inputs set on its material
	private void PrepareMaterial(float sourceScale)
	{
		bool bloom = m_bloomOn && VitaPostFx.BloomWanted && m_bloom != null && m_bloom.UpdateGlow(m_scene, sourceScale);
		Texture glow = bloom && m_bloom.CompositeMaterial != null ? m_bloom.CompositeMaterial.GetTexture(BloomTexId) : null;
		m_material.SetTexture(MainTexId, m_scene);
		m_material.SetTexture(BloomTexId, glow != null ? glow : Texture2D.blackTexture);
		m_material.SetFloat(GlowIntensityId, glow != null ? glowIntensity * VitaPostFx.BloomStrength : 0f);
		m_material.SetVector(ColorBiasId, VitaPostFx.ScreenColorBias ? colorBias : Vector4.zero);
	}

	// Draws the camera through the composer into a texture of the caller's (previews, screenshots): the image the screen
	// would get, at full size, without the weapon and HUD
	public void RenderTo(RenderTexture target)
	{
		if (!Init())
		{
			return;
		}
		if (!EnsureScene(Mathf.Max(16, Mathf.RoundToInt(target.width * renderScale)), Mathf.Max(16, Mathf.RoundToInt(target.height * renderScale))))
		{
			return;
		}
		RenderTexture prev = m_camera.targetTexture;
		m_camera.targetTexture = m_scene;
		m_inRenderTo = true;
		m_camera.Render();
		m_inRenderTo = false;
		m_camera.targetTexture = prev;
		m_rendering = false;
		PrepareMaterial((float)m_scene.width / target.width);
		Graphics.Blit(m_scene, target, m_material, PassBlit);
	}

	private static Mesh Quad
	{
		get
		{
			if (s_quad == null)
			{
				s_quad = new Mesh();
				s_quad.name = "VitaFrameComposer quad";
				s_quad.hideFlags = HideFlags.HideAndDontSave;
				s_quad.vertices = new Vector3[]
				{
					new Vector3(-1f, -1f, 0f), new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f), new Vector3(1f, -1f, 0f)
				};
				s_quad.uv = new Vector2[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
				s_quad.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
				s_quad.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
				s_quad.UploadMeshData(true);
			}
			return s_quad;
		}
	}

	private bool EnsureScene(int w, int h)
	{
		int aa = (msaa && m_camera.allowMSAA) ? Mathf.Max(1, QualitySettings.antiAliasing) : 1;
		if (m_scene != null && m_scene.width == w && m_scene.height == h && m_scene.antiAliasing == aa && m_scene.IsCreated())
		{
			return true;
		}
		if (m_camera.targetTexture == m_scene && m_scene != null)
		{
			m_camera.targetTexture = null;
		}
		ReleaseScene();
		m_scene = new RenderTexture(w, h, 24, RenderTextureFormat.Default);
		m_scene.name = "VitaFrameComposer scene";
		m_scene.filterMode = FilterMode.Bilinear;
		m_scene.wrapMode = TextureWrapMode.Clamp;
		m_scene.antiAliasing = aa;
		if (!m_scene.Create())
		{
			Debug.LogError("VitaFrameComposer: could not create a " + w + "x" + h + " (MSAA " + aa + ") scene texture; drawing straight to the screen from now on.");
			ReleaseScene();
			m_sceneFailed = true;
			return false;
		}
		Debug.Log("VitaFrameComposer: scene texture " + w + "x" + h + " MSAA " + aa + " for '" + name + "'");
		return true;
	}

	private void ReleaseScene()
	{
		if (m_scene != null)
		{
			m_scene.Release();
			Destroy(m_scene);
			m_scene = null;
		}
	}

	private Camera FindOverlay()
	{
		if (overlay != null)
		{
			return overlay.isActiveAndEnabled && overlay.depth > m_camera.depth ? overlay : null;
		}
		if (Camera.allCamerasCount > s_cameras.Length)
		{
			s_cameras = new Camera[Camera.allCamerasCount * 2];
		}
		int n = Camera.GetAllCameras(s_cameras);
		Camera best = null;
		Rect full = new Rect(0f, 0f, 1f, 1f);
		for (int i = 0; i < n; i++)
		{
			Camera c = s_cameras[i];
			if (c == m_camera || c.depth <= m_camera.depth || c.targetTexture != null || c.rect != full
				|| (c.clearFlags != CameraClearFlags.Depth && c.clearFlags != CameraClearFlags.Nothing))
			{
				continue;
			}
			if (best == null || c.depth < best.depth)
			{
				best = c;
			}
		}
		// a camera between the two (another full-screen one drawing first) would be overwritten: then do without
		for (int i = 0; i < n && best != null; i++)
		{
			Camera c = s_cameras[i];
			if (c != m_camera && c != best && c.depth > m_camera.depth && c.depth < best.depth && c.targetTexture == null)
			{
				best = null;
			}
		}
		for (int i = 0; i < n; i++)
		{
			s_cameras[i] = null;
		}
		return best;
	}

	private void Detach()
	{
		if (m_commandsOn != null && m_commands != null)
		{
			m_commandsOn.RemoveCommandBuffer(CameraEvent.BeforeForwardOpaque, m_commands);
		}
		m_commandsOn = null;
	}
}
