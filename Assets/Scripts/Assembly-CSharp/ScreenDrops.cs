#define DEBUG
using System.Collections.Generic;
using UnityEngine;

public class ScreenDrops : MonoBehaviour
{
	private struct DecalInfo
	{
		public Vector2 m_Pos;

		public Vector2 m_Size;

		public Vector2 m_UVMin;

		public Vector2 m_UVMax;

		public float m_Rot;

		public float m_SpawnTime;

		public float m_Duration;

		public bool m_IsDrop;

		public int m_Id;

		public float m_VelY;

		// Per-drop blend between m_DropColorA and m_DropColorB, picked once at spawn.
		public float m_ColorT;

		// Goo blob colour (see SpawnGoo); alpha 0 = a plain water drop. Sent to the shaders as the
		// vertex colour, so poison and vomit goo can be on screen at once in their own colours.
		public Color m_GooColor;

		// Already wiped off and fading out (WipeGoo).
		public bool m_Wiped;
	}

	// How long a wiped-off goo blob takes to fade away.
	private const float GooWipeFadeTime = 0.25f;

	public static ScreenDrops Instance;

	public Vector2 m_DropMinSize = new Vector2(0.05f, 0.05f);

	public Vector2 m_DropMaxSize = new Vector2(0.26f, 0.26f);

	public float m_DropsDuration = 3.5f;

	public float m_DropsDurationVariation = 0.6f;

	public uint m_MaxVisibleDrops = 24u;

	protected MeshFilter m_MeshFilter;

	protected MeshRenderer m_MeshRenderer;

	private Material m_Material;

	protected Mesh m_Mesh;

	protected uint m_DecalsVersion;

	protected uint m_BuffersVersion;

	protected float m_AspectRatio = 1f;

	protected bool m_PrevDbgBtnState;

	protected uint m_NumSpawnedDrops;

	// Sliced normal map layout. Each drop is assigned one tile at spawn time and keeps it
	// for its whole lifetime (the tile is stored in DecalInfo, never re-rolled).
	public int m_DropsTexTilesX = 2;

	public int m_DropsTexTilesY = 2;

	// Each drop's vertex colour is a lerp between these two, chosen per drop at spawn.
	Color m_DropColorA = new Color(1.0f, 1.0f, 1.0f, 1.0f);

	Color m_DropColorB = new Color(0.4f, 0.4f, 0.4f, 1.0f);

	private List<DecalInfo> m_Decals = new List<DecalInfo>();

	private void Awake()
	{
		if (!Instance)
		{
			Instance = this;
			InitMeshes();
		}
	}

	// ScreenDrops is not placed in any scene, so create it on demand (e.g. the
	// first time the player walks under a water-drip trigger).
	public static ScreenDrops EnsureInstance()
	{
		if (Instance == null)
		{
			GameObject gameObject = new GameObject("ScreenDrops");
			gameObject.AddComponent<ScreenDrops>();
		}
		return Instance;
	}

	private void OnDestroy()
	{
		Instance = null;
	}

	private void LateUpdate()
	{
		if (Camera.main == null)
		{
			return;
		}
		m_AspectRatio = (float)Screen.width / (float)Screen.height;
		KillOldDecals();
		if (m_Decals.Count > 0)
		{
			// Rebuild every frame so the per-drop fade (vertex.z) updates smoothly.
			UpdateMeshBuffers();
			m_BuffersVersion = m_DecalsVersion;
		}
		else if (m_BuffersVersion != m_DecalsVersion)
		{
			UpdateMeshBuffers();
			m_BuffersVersion = m_DecalsVersion;
		}
		// Revive the WaterDropletsMgr behaviour: the refraction image effect is only
		// enabled while drops are actually on screen - and only on the Ultra path, so
		// the cheap path never pays for the RenderTexture + full-screen blit.
		if (MFRefractionEffects.Instance != null)
		{
			bool wantEnabled = UseRefractionPath && m_Decals.Count > 0;
			if (MFRefractionEffects.Instance.enabled != wantEnabled)
			{
				MFRefractionEffects.Instance.enabled = wantEnabled;
			}
		}
	}

	private void InitMeshes()
	{
		base.gameObject.AddComponent<MeshFilter>();
		base.gameObject.AddComponent<MeshRenderer>();
		base.gameObject.name = "ScreenDrops";
		m_MeshFilter = (MeshFilter)GetComponent(typeof(MeshFilter));
		m_MeshRenderer = (MeshRenderer)GetComponent(typeof(MeshRenderer));
		m_Mesh = m_MeshFilter.mesh;

		// Two quality paths, same mesh:
		//  Ultra  -> MFRefractionEffects draws this mesh through the screen-refraction
		//            image effect (true distortion, but costs a RenderTexture + a
		//            full-screen blit every frame while it rains).
		//  Others -> render the mesh directly with a procedural specular sheen. No RT,
		//            no blit, no grab pass; only the drop's own pixels are shaded.
		if (UseRefractionPath)
		{
			m_MeshRenderer.enabled = false;
		}
		else
		{
			// Prefer an authored material asset, so the droplet normal map and the
			// environment cubemap can be assigned in the inspector. A material built
			// from the bare shader would get the property defaults instead - which
			// still renders (flat normal + no cube = the old procedural sheen), just
			// without the authored detail.
			Material asset = Resources.Load("screendrops_sheen", typeof(Material)) as Material;
			if (asset != null)
			{
				m_Material = asset;
			}
			else
			{
				Shader shader = Shader.Find("MADFINGER/FX/ScreenDropsSheen");
				if (shader != null)
				{
					m_Material = new Material(shader);
				}
			}
			if (m_Material != null)
			{
				m_Material.SetFloat("_FlipY", ClipYSign);
				m_MeshRenderer.material = m_Material;
				m_MeshRenderer.castShadows = false;
				m_MeshRenderer.receiveShadows = false;
				m_MeshRenderer.enabled = true;
			}
			else
			{
				Debug.LogError("ScreenDrops: 'MADFINGER/FX/ScreenDropsSheen' not found; falling back to refraction path.");
				m_MeshRenderer.enabled = false;
			}
		}
	}

	// The sheen shader writes clip space by hand instead of going through the
	// projection matrix, so it cannot infer the platform's clip-space Y convention -
	// it has to be handed to it. The editor (D3D11) wants the built-in negation;
	// the Vita's GXM backend uses the opposite convention, which flipped the Y axis
	// and made the drops appear to fall upwards.
	//
	// This applies ONLY to the sheen path, which a MeshRenderer draws into the
	// camera's buffer. The Ultra refraction path is drawn with Graphics.DrawMeshNow
	// into a RenderTexture, where Unity already handles the flip - applying this
	// there inverted the image refracted inside each drop.
	//
	// If the sheen drops ever rise on a platform, this is the single value to invert.
	//
	// Since the post-processing restore (VitaFrameComposer) the sheen shader takes the sign from Unity's
	// _ProjectionParams.x instead, which gives the same values here (editor -y, Vita screen +y) and is also right when
	// the world camera draws into the composer's texture. _FlipY is still set but unused.
	public static float ClipYSign
	{
		get
		{
			if (Application.platform == RuntimePlatform.PSP2)
			{
				return -1f;
			}
			return 1f;
		}
	}

	// The expensive refraction path is reserved for the highest detail setting.
	public static bool UseRefractionPath
	{
		get
		{
			return DeviceInfo.PerformanceGrade == DeviceInfo.Performance.UltraHigh;
		}
	}

	private void UpdateMeshBuffers()
	{
		int num = m_Decals.Count * 4 + 2;
		int num2 = m_Decals.Count * 2;
		Vector3[] array = new Vector3[num];
		Vector2[] array2 = new Vector2[num];
		Vector2[] array3 = new Vector2[num];
		// uv3 = tile origin, uv4 = tile size, in the sliced normal map's UV space.
		Vector2[] tileOrigins = new Vector2[num];
		Vector2[] tileSizes = new Vector2[num];
		// Vertex colour: lerp between the two drop colours, one value per drop.
		Color[] colors = new Color[num];
		int[] array4 = new int[num2 * 3];
		int num3 = 0;
		int num4 = 0;
		foreach (DecalInfo decal in m_Decals)
		{
			array4[num4++] = 3 + num3;
			array4[num4++] = 1 + num3;
			array4[num4++] = 0 + num3;
			array4[num4++] = 3 + num3;
			array4[num4++] = 2 + num3;
			array4[num4++] = 1 + num3;
			float num5 = Mathf.Cos(decal.m_Rot);
			float num6 = Mathf.Sin(decal.m_Rot);
			// The refraction shader reads vertex.z as the drop intensity: 1 at spawn,
			// fading to 0 at the end of its lifetime so drops fade out instead of popping.
			float dropElapsed = Time.timeSinceLevelLoad - decal.m_SpawnTime;
			float z = Mathf.Clamp01(1f - dropElapsed / decal.m_Duration);
			Vector2 size = decal.m_Size;
			// Slide the drop down the screen over its lifetime.
			Vector2 dropPos = decal.m_Pos;
			dropPos.y -= decal.m_VelY * dropElapsed;
			Vector2 vector = dropPos - size * 0.5f;
			Vector2 tileOrigin = decal.m_UVMin;
			Vector2 tileSize = decal.m_UVMax - decal.m_UVMin;
			float y = (decal.m_IsDrop ? 1 : 0);
			float num7 = vector[0] + 0.5f * size[0];
			float num8 = vector[1] + 0.5f * size[1];
			float num9 = vector[0];
			float num10 = vector[1];
			array[num3].x = num7 + (num9 - num7) * num5 - (num10 - num8) * num6;
			array[num3].y = num8 + ((num9 - num7) * num6 + (num10 - num8) * num5) * m_AspectRatio;
			array[num3].z = z;
			array2[num3].x = -1f;
			array2[num3].y = -1f;
			array3[num3].x = decal.m_Duration;
			array3[num3].y = y;
			num3++;
			num9 = vector[0] + size[0];
			num10 = vector[1];
			array[num3].x = num7 + (num9 - num7) * num5 - (num10 - num8) * num6;
			array[num3].y = num8 + ((num9 - num7) * num6 + (num10 - num8) * num5) * m_AspectRatio;
			array[num3].z = z;
			array2[num3].x = 1f;
			array2[num3].y = -1f;
			array3[num3].x = decal.m_Duration;
			array3[num3].y = y;
			num3++;
			num9 = vector[0] + size[0];
			num10 = vector[1] + size[1];
			array[num3].x = num7 + (num9 - num7) * num5 - (num10 - num8) * num6;
			array[num3].y = num8 + ((num9 - num7) * num6 + (num10 - num8) * num5) * m_AspectRatio;
			array[num3].z = z;
			array2[num3].x = 1f;
			array2[num3].y = 1f;
			array3[num3].x = decal.m_Duration;
			array3[num3].y = 0f;
			num3++;
			num9 = vector[0];
			num10 = vector[1] + size[1];
			array[num3].x = num7 + (num9 - num7) * num5 - (num10 - num8) * num6;
			array[num3].y = num8 + ((num9 - num7) * num6 + (num10 - num8) * num5) * m_AspectRatio;
			array[num3].z = z;
			array2[num3].x = -1f;
			array2[num3].y = 1f;
			array3[num3].x = decal.m_Duration;
			array3[num3].y = 0f;
			num3++;
			// The four vertices of this drop all share its tile and colour.
			// Water: rgb = the per-drop A/B shade (the shaders scale the drop's bend by it), alpha 0.
			// Goo: rgb = the goo colour, a little darker or lighter per blob; alpha = goo strength.
			Color dropColor;
			if (decal.m_GooColor.a > 0f)
			{
				dropColor = decal.m_GooColor * Mathf.Lerp(0.8f, 1.1f, decal.m_ColorT);
				dropColor.a = decal.m_GooColor.a;
			}
			else
			{
				dropColor = Color.Lerp(m_DropColorA, m_DropColorB, decal.m_ColorT);
				dropColor.a = 0f;
			}
			for (int k = num3 - 4; k < num3; k++)
			{
				tileOrigins[k] = tileOrigin;
				tileSizes[k] = tileSize;
				colors[k] = dropColor;
			}
		}
		array[num3].x = -9999f;
		array[num3].y = -9999f;
		array[num3].z = -9999f;
		num3++;
		array[num3].x = 9999f;
		array[num3].y = 9999f;
		array[num3].z = 9999f;
		num3++;
		m_Mesh.Clear();
		m_Mesh.vertices = array;
		m_Mesh.uv = array2;
		m_Mesh.uv2 = array3;
		m_Mesh.uv3 = tileOrigins;
		m_Mesh.uv4 = tileSizes;
		m_Mesh.colors = colors;
		m_Mesh.triangles = array4;
		m_Mesh.RecalculateBounds();
	}

	private void KillOldDecals()
	{
		float time = Time.timeSinceLevelLoad;
		uint num = 0u;
		for (int num2 = m_Decals.Count - 1; num2 >= 0; num2--)
		{
			if (time - m_Decals[num2].m_SpawnTime > m_Decals[num2].m_Duration)
			{
				if (m_Decals[num2].m_IsDrop)
				{
					DebugUtils.Assert(m_NumSpawnedDrops != 0);
					m_NumSpawnedDrops--;
				}
				m_Decals.RemoveAt(num2);
				num++;
			}
		}
		if (num != 0)
		{
			m_DecalsVersion++;
		}
	}

	private void KillDecalById(int id)
	{
		for (int num = m_Decals.Count - 1; num >= 0; num--)
		{
			if (m_Decals[num].m_Id == id)
			{
				m_Decals.RemoveAt(num);
			}
		}
	}

	// Pick a drop's normal-map tile. Done once at spawn; the drop keeps it for its lifetime.
	private void PickTile(ref DecalInfo item)
	{
		int tilesX = Mathf.Max(1, m_DropsTexTilesX);
		int tilesY = Mathf.Max(1, m_DropsTexTilesY);
		float tileW = 1f / (float)tilesX;
		float tileH = 1f / (float)tilesY;
		int col = Random.Range(0, tilesX);
		int row = Random.Range(0, tilesY);
		item.m_UVMin = new Vector2(col * tileW, row * tileH);
		item.m_UVMax = new Vector2(item.m_UVMin.x + tileW, item.m_UVMin.y + tileH);
	}

	// One goo blob: the final mission's poison (GobEffectBlood) or a vomit hit (GobEffect). Same
	// mesh, tiles and shaders as the rain. pos is in NDC (-1..1, +y = top of the screen), size is
	// the width in the same units as m_DropMinSize, slideSpeed is the downward drift in NDC
	// units/sec. color: rgb = goo colour, a = strength (how opaque the blob is below Ultra, how
	// strongly it tints the view on Ultra).
	public bool SpawnGoo(Vector2 pos, float size, float duration, float slideSpeed, Color color)
	{
		if (m_NumSpawnedDrops >= m_MaxVisibleDrops)
		{
			return false;
		}
		DecalInfo item = default(DecalInfo);
		item.m_Pos = pos;
		item.m_Size[0] = size;
		// Rounder than a water drop.
		item.m_Size[1] = size * Random.Range(0.9f, 1.2f);
		item.m_VelY = slideSpeed;
		item.m_ColorT = Random.value;
		PickTile(ref item);
		item.m_Rot = 0f;
		item.m_SpawnTime = Time.timeSinceLevelLoad;
		item.m_Duration = duration;
		item.m_IsDrop = true;
		item.m_Id = -1;
		// Alpha 0 would make it a water drop.
		color.a = Mathf.Max(color.a, 0.01f);
		item.m_GooColor = color;
		m_NumSpawnedDrops++;
		m_Decals.Add(item);
		m_DecalsVersion++;
		return true;
	}

	// Wipe goo off where a finger swipes (GobEffect.CleanGob). pos is in NDC like SpawnGoo, radius
	// is the finger's reach in NDC x units. Touched blobs stop sliding and fade out over
	// GooWipeFadeTime. Water drops can't be wiped. Returns true if any goo is on screen.
	public bool WipeGoo(Vector2 pos, float radius)
	{
		float now = Time.timeSinceLevelLoad;
		bool anyGoo = false;
		for (int i = 0; i < m_Decals.Count; i++)
		{
			DecalInfo decal = m_Decals[i];
			if (decal.m_GooColor.a <= 0f)
			{
				continue;
			}
			anyGoo = true;
			if (decal.m_Wiped)
			{
				continue;
			}
			float elapsed = now - decal.m_SpawnTime;
			float z = 1f - elapsed / decal.m_Duration;
			if (z <= 0f)
			{
				continue;
			}
			Vector2 center = decal.m_Pos;
			center.y -= decal.m_VelY * elapsed;
			// The blob's quad is stretched in y by the aspect ratio (see UpdateMeshBuffers), and so
			// is the radius, so both are round in pixels.
			float dx = (pos.x - center.x) / (decal.m_Size.x * 0.5f + radius);
			float dy = (pos.y - center.y) / ((decal.m_Size.y * 0.5f + radius) * m_AspectRatio);
			if (dx * dx + dy * dy > 1f)
			{
				continue;
			}
			// Freeze it where it is, and re-time it so its fade (vertex z) runs from its current
			// value to 0 over GooWipeFadeTime; KillOldDecals then removes it as usual.
			decal.m_Pos = center;
			decal.m_VelY = 0f;
			decal.m_Duration = GooWipeFadeTime / z;
			decal.m_SpawnTime = now - (1f - z) * decal.m_Duration;
			decal.m_Wiped = true;
			m_Decals[i] = decal;
		}
		return anyGoo;
	}

	public void SpawnDrops(uint cnt)
	{
		float time = Time.timeSinceLevelLoad;
		for (uint num2 = 0u; num2 < cnt; num2++)
		{
			if (m_NumSpawnedDrops >= m_MaxVisibleDrops)
			{
				break;
			}
			DecalInfo item = default(DecalInfo);
			float value = Random.Range(m_DropMinSize[0], m_DropMaxSize[0]);
			item.m_Pos[0] = Random.Range(-1f, 1f);
			item.m_Pos[1] = Random.Range(-1f, 1f);
			item.m_Size[0] = value;
			// Taller than wide -> teardrop-ish, with per-drop variation.
			item.m_Size[1] = value * Random.Range(1.1f, 1.5f);
			// Downward drift speed (NDC units/sec); bigger drops run faster.
			item.m_VelY = Random.Range(0.14f, 0.3f) + value * 0.6f;
			item.m_ColorT = Random.value;
			PickTile(ref item);
			item.m_Rot = 0f;
			item.m_SpawnTime = time;
			item.m_Duration = m_DropsDuration + Random.Range(0f, m_DropsDuration * m_DropsDurationVariation);
			item.m_IsDrop = true;
			item.m_Id = -1;
			m_NumSpawnedDrops++;
			m_Decals.Add(item);
		}
		m_DecalsVersion++;
	}

	private void DbgEmitDecals()
	{
		bool button = Input.GetButton("Fire1");
		if (button && !m_PrevDbgBtnState)
		{
			SpawnDrops(30u);
		}
		m_PrevDbgBtnState = button;
	}

	public int NumDecals()
	{
		return m_Decals.Count;
	}

	public Mesh GetMesh()
	{
		return m_Mesh;
	}
}