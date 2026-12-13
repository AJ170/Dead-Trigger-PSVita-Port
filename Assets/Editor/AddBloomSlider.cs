using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Tools > GUI > Add Bloom Slider: adds the BLOOM row (GuiOptionsMenu's "Bloom_Slider" and its label) to the graphics page
// of the options menu (MainOpt > 00Sounds_Layout > Controls_Pivot) in both scenes that carry it: City.unity (the city
// map) and Gui_16_9.unity (missions; Gui_4_3 is never loaded on the Vita). Run once; it skips a scene that already has
// the row, and saves each scene it changes.
//
// As GuiOptionCloner does by hand, the row is cloned from widgets already on the page, so it keeps the game's look:
// the slider from Music_Slider (0..1), the label from VSync_Label (plain text, no translation ID). Every child of a
// clone is renamed, because GUIBase_Layout.GetWidget() returns the first name match. The row goes one row spacing
// below the page's lowest label (GUI y grows downward here: the page title is at the most negative y). Nudge it with
// the Option Widget Cloner afterwards if it needs it.
public static class AddBloomSlider
{
	private static readonly string[] ScenePaths = { "Assets/Levels/Game/City.unity", "Assets/Levels/Menu/Gui_16_9.unity" };

	private const string SliderName = "Bloom_Slider";

	private const string LabelName = "Bloom_Label";

	private const string LabelText = "BLOOM";

	[MenuItem("Tools/GUI/Add Bloom Slider")]
	public static void Run()
	{
		if (EditorApplication.isPlayingOrWillChangePlaymode)
		{
			EditorUtility.DisplayDialog("Add Bloom Slider", "Leave Play mode first.", "OK");
			return;
		}
		foreach (string path in ScenePaths)
		{
			Scene open = SceneManager.GetSceneByPath(path);
			if (open.IsValid() && open.isLoaded && open.isDirty)
			{
				EditorUtility.DisplayDialog("Add Bloom Slider", path + " is open with unsaved changes. Save or discard them first, so this tool's save cannot include them.", "OK");
				return;
			}
		}
		List<string> report = new List<string>();
		foreach (string path in ScenePaths)
		{
			report.Add(AddTo(path));
		}
		string text = string.Join("\n", report.ToArray());
		Debug.Log("[AddBloomSlider]\n" + text);
		EditorUtility.DisplayDialog("Add Bloom Slider", text, "OK");
	}

	private static string AddTo(string path)
	{
		Scene scene = SceneManager.GetSceneByPath(path);
		bool opened = false;
		if (!scene.IsValid() || !scene.isLoaded)
		{
			scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
			opened = true;
		}
		try
		{
			List<Transform> pivots = new List<Transform>();
			foreach (GameObject root in scene.GetRootGameObjects())
			{
				foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
				{
					if (t.name == "00Sounds_Layout")
					{
						Transform p = t.Find("Controls_Pivot");
						if (p != null && p.Find("Music_Slider") != null)
						{
							pivots.Add(p);
						}
					}
				}
			}
			if (pivots.Count != 1)
			{
				return path + ": expected one 00Sounds_Layout/Controls_Pivot with a Music_Slider, found " + pivots.Count + " - nothing changed";
			}
			Transform pivot = pivots[0];
			if (pivot.Find(SliderName) != null || pivot.Find(LabelName) != null)
			{
				return path + ": already has the BLOOM row - nothing changed";
			}
			Transform musicSlider = pivot.Find("Music_Slider");
			Transform vsyncLabel = pivot.Find("VSync_Label");
			if (vsyncLabel == null)
			{
				return path + ": no VSync_Label to copy - nothing changed";
			}

			// the rows: one *_Label per row, directly under the pivot
			List<float> rows = new List<float>();
			for (int i = 0; i < pivot.childCount; i++)
			{
				Transform c = pivot.GetChild(i);
				if (c.name.EndsWith("_Label") && c.GetComponent<GUIBase_Widget>() != null)
				{
					rows.Add(c.localPosition.y);
				}
			}
			rows.Sort();
			if (rows.Count < 2)
			{
				return path + ": fewer than 2 rows on the page - nothing changed";
			}
			float spacing = (rows[rows.Count - 1] - rows[0]) / (rows.Count - 1);
			float y = rows[rows.Count - 1] + spacing;

			GameObject slider = Clone(musicSlider, SliderName, y);
			GUIBase_Slider s = slider.GetComponent<GUIBase_Slider>();
			if (s != null)
			{
				SerializedObject so = new SerializedObject(s);
				so.FindProperty("m_MinValue").floatValue = 0f;
				so.FindProperty("m_MaxValue").floatValue = 1f;
				so.FindProperty("m_InitValue").floatValue = 0f;
				so.ApplyModifiedPropertiesWithoutUndo();
			}

			GameObject label = Clone(vsyncLabel, LabelName, y);
			foreach (GUIBase_Label l in label.GetComponentsInChildren<GUIBase_Label>(true))
			{
				SerializedObject so = new SerializedObject(l);
				SetString(so, "m_Text", LabelText);
				SetString(so, "m_TextDyn", LabelText);
				SerializedProperty id = so.FindProperty("m_TextID");
				if (id != null)
				{
					id.intValue = 0;
				}
				so.ApplyModifiedPropertiesWithoutUndo();
			}

			EditorSceneManager.MarkSceneDirty(scene);
			if (!EditorSceneManager.SaveScene(scene))
			{
				return path + ": added the row at y " + y.ToString("F1") + " but the save FAILED - save the scene yourself";
			}
			return path + ": added the BLOOM row at y " + y.ToString("F1") + " (rows were " + rows.Count + ", spacing " + spacing.ToString("F1") + ") and saved";
		}
		finally
		{
			if (opened)
			{
				EditorSceneManager.CloseScene(scene, true);
			}
		}
	}

	// A copy of src under the same parent, right after it in the hierarchy, at src's x and the given y, with every
	// object in it renamed so none keeps a name the original uses
	private static GameObject Clone(Transform src, string newName, float y)
	{
		GameObject clone = Object.Instantiate(src.gameObject, src.parent) as GameObject;
		clone.name = newName;
		clone.transform.localRotation = src.localRotation;
		clone.transform.localScale = src.localScale;
		clone.transform.localPosition = new Vector3(src.localPosition.x, y, src.localPosition.z);
		clone.transform.SetSiblingIndex(src.parent.childCount - 1);
		foreach (Transform t in clone.GetComponentsInChildren<Transform>(true))
		{
			if (t == clone.transform)
			{
				continue;
			}
			t.name = t.name.StartsWith(src.name) ? newName + t.name.Substring(src.name.Length) : newName + "_" + t.name;
		}
		return clone;
	}

	private static void SetString(SerializedObject so, string property, string value)
	{
		SerializedProperty p = so.FindProperty(property);
		if (p != null)
		{
			p.stringValue = value;
		}
	}
}
