using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Renders each mission level before and after the post-processing restore (VitaPostFx), for checking the look without a
// console. Before: the world camera straight to the screen, no bloom, no lens flares, Kane's shader tint. After:
// VitaFrameComposer (90% image, VitaBloom glow, colour bias in its pass) and the restored lens flares.
//
// Views: from a spot that sees as many lens flares as possible (a few metres from a flare, line of sight checked with the
// flares' own ignore layers), and from the first player spawn point.
//
// Batch mode (the editor closed):
//   Unity.exe -batchmode -quit -projectPath <project> -executeMethod PostFxPreview.Run -previewOut <dir>
//     [-previewScenes mall,subway] -logFile <log>
public static class PostFxPreview
{
	private const int Width = 960, Height = 544;

	private static readonly string[] Missions =
	{
		"arealights", "graveyard", "graveyard_final", "arena_3", "northpole", "blue_corridors", "bunkr_2", "bunkr_2b",
		"mall", "strecha", "subway", "ulicka_01", "ulicka_night", "underpass"
	};

	[MenuItem("Tools/Vita/Post FX preview (all missions)")]
	public static void RunFromMenu()
	{
		RenderAll(Path.Combine(Path.GetDirectoryName(Application.dataPath), "Tools/postfx_preview"), Missions);
	}

	public static void Run()
	{
		string[] args = System.Environment.GetCommandLineArgs();
		string outDir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Tools/postfx_preview");
		string[] scenes = Missions;
		for (int i = 0; i < args.Length - 1; i++)
		{
			if (args[i] == "-previewOut")
			{
				outDir = args[i + 1];
			}
			else if (args[i] == "-previewScenes")
			{
				scenes = args[i + 1].Split(',');
			}
		}
		RenderAll(outDir, scenes);
	}

	private static void RenderAll(string outDir, string[] scenes)
	{
		Directory.CreateDirectory(outDir);
		foreach (string scene in scenes)
		{
			try
			{
				RenderScene(scene, outDir);
			}
			catch (System.Exception e)
			{
				Debug.LogError("PostFxPreview: " + scene + ": " + e);
			}
		}
		Debug.Log("PostFxPreview: done, images in " + outDir);
	}

	private static void RenderScene(string scene, string outDir)
	{
		EditorSceneManager.OpenScene("Assets/Levels/Test/" + scene + ".unity", OpenSceneMode.Single);
		// flare groups are switched on at load by GameFlowInitializer: switch them (and their parents) on here
		List<LensFlare> flares = new List<LensFlare>();
		foreach (LensFlare f in Resources.FindObjectsOfTypeAll<LensFlare>())
		{
			if (f == null || f.hideFlags != HideFlags.None || !f.gameObject.scene.IsValid())
			{
				continue;
			}
			for (Transform t = f.transform; t != null; t = t.parent)
			{
				t.gameObject.SetActive(true);
			}
			flares.Add(f);
		}
		VitaPostFx.Setup();
		BloomAndFlares source = Object.FindObjectOfType<BloomAndFlares>();
		if (source == null)
		{
			Debug.LogWarning("PostFxPreview: " + scene + ": no world camera with BloomAndFlares");
			return;
		}
		Camera cam = source.GetComponent<Camera>();
		VitaFrameComposer composer = cam.GetComponent<VitaFrameComposer>();
		FlareLayer flareLayer = cam.GetComponent<FlareLayer>();
		VitaFrameComposer.TestScreenWidth = Width;
		VitaFrameComposer.TestScreenHeight = Height;

		List<KeyValuePair<string, ViewPose>> views = new List<KeyValuePair<string, ViewPose>>();
		ViewPose flareView;
		int seen;
		if (FlareView(cam, flares, out flareView, out seen))
		{
			views.Add(new KeyValuePair<string, ViewPose>("flares" + seen, flareView));
		}
		SpawnPointPlayer spawn = Object.FindObjectOfType<SpawnPointPlayer>();
		if (spawn != null)
		{
			views.Add(new KeyValuePair<string, ViewPose>("spawn", new ViewPose(spawn.transform.position + Vector3.up * 1.7f, spawn.transform.rotation)));
		}

		RenderTexture rt = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
		rt.antiAliasing = Mathf.Max(1, QualitySettings.antiAliasing);
		RenderTexture flat = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32);
		foreach (KeyValuePair<string, ViewPose> view in views)
		{
			cam.transform.position = view.Value.position;
			cam.transform.rotation = view.Value.rotation;
			Physics.SyncTransforms();

			// before: straight to the target, no flares, the shaders' tint
			if (flareLayer != null)
			{
				flareLayer.enabled = false;
			}
			VitaPostFx.SetShaderTint(false);
			cam.targetTexture = rt;
			cam.Render();
			cam.targetTexture = null;
			Graphics.Blit(rt, flat);
			Save(flat, Path.Combine(outDir, scene + "_" + view.Key + "_before.png"));

			// after: the composer with bloom and colour bias, flares on (rendered a few times so their fades settle)
			if (flareLayer != null)
			{
				flareLayer.enabled = true;
			}
			VitaPostFx.SetShaderTint(true);
			for (int i = 0; i < 4; i++)
			{
				composer.RenderTo(flat);
			}
			Save(flat, Path.Combine(outDir, scene + "_" + view.Key + "_after.png"));
		}
		rt.Release();
		flat.Release();
		VitaFrameComposer.TestScreenWidth = 0;
		VitaFrameComposer.TestScreenHeight = 0;
		Debug.Log("PostFxPreview: " + scene + ": " + views.Count + " views, " + flares.Count + " flares");
	}

	private struct ViewPose
	{
		public Vector3 position;

		public Quaternion rotation;

		public ViewPose(Vector3 p, Quaternion r)
		{
			position = p;
			rotation = r;
		}
	}

	// the eye spot, a few metres from some flare, from which the most flares are in view and in line of sight
	private static bool FlareView(Camera cam, List<LensFlare> flares, out ViewPose best, out int bestCount)
	{
		best = default(ViewPose);
		bestCount = 0;
		float bestScore = 0f;
		int mask = ~3862; // the flares' m_IgnoreLayers
		float tanHalf = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
		float aspect = (float)Width / Height;
		foreach (LensFlare target in flares)
		{
			Vector3 tp = target.transform.position;
			for (int a = 0; a < 12; a++)
			{
				float ang = a * 30f * Mathf.Deg2Rad;
				foreach (float dist in new float[] { 6f, 11f })
				{
					Vector3 eye = tp + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * dist;
					// stand where the player can walk (on the NavMesh, near the floor below), eye height 1.7 m
					UnityEngine.AI.NavMeshHit floor;
					if (!UnityEngine.AI.NavMesh.SamplePosition(new Vector3(eye.x, tp.y - 3f, eye.z), out floor, 5f, UnityEngine.AI.NavMesh.AllAreas)
						|| Vector2.Distance(new Vector2(floor.position.x, floor.position.z), new Vector2(eye.x, eye.z)) > 2f)
					{
						continue;
					}
					eye = floor.position + Vector3.up * 1.7f;
					if (Physics.CheckSphere(eye, 0.3f, mask) || Blocked(eye, tp, mask))
					{
						continue;
					}
					Quaternion rot = Quaternion.LookRotation(tp - eye);
					// level-ish view: no more than 35 degrees up or down
					Vector3 e = rot.eulerAngles;
					float pitch = Mathf.DeltaAngle(0f, e.x);
					rot = Quaternion.Euler(Mathf.Clamp(pitch, -35f, 35f), e.y, 0f);
					Matrix4x4 w2c = Matrix4x4.TRS(eye, rot, Vector3.one).inverse;
					int count = 0;
					float score = 0f;
					foreach (LensFlare f in flares)
					{
						Vector3 c = w2c.MultiplyPoint(f.transform.position);
						c.z = -c.z;
						if (c.z < 0.5f || c.z > 60f || Mathf.Abs(c.x / (c.z * tanHalf * aspect)) > 0.9f || Mathf.Abs(c.y / (c.z * tanHalf)) > 0.9f)
						{
							continue;
						}
						if (Blocked(eye, f.transform.position, mask))
						{
							continue;
						}
						count++;
						score += 1f / (1f + c.z * 0.05f);
					}
					if (score > bestScore)
					{
						bestScore = score;
						bestCount = count;
						best = new ViewPose(eye, rot);
					}
				}
			}
		}
		return bestCount > 0;
	}

	private static bool Blocked(Vector3 eye, Vector3 p, int mask)
	{
		Vector3 d = p - eye;
		float dist = d.magnitude;
		float reach = dist - Mathf.Max(0.3f, dist * 0.03f);
		return reach > 0f && Physics.Raycast(eye, d / dist, reach, mask);
	}

	private static void Save(RenderTexture rt, string path)
	{
		RenderTexture prev = RenderTexture.active;
		RenderTexture.active = rt;
		Texture2D tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
		tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
		tex.Apply();
		RenderTexture.active = prev;
		File.WriteAllBytes(path, tex.EncodeToPNG());
		Object.DestroyImmediate(tex);
	}
}
