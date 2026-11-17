using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AI;

// Moves Off-Mesh Link endpoints back onto the baked NavMesh so the links actually attach.
//
// When the NavMesh is re-baked (e.g. with NavMeshSurface and an agent radius), the walkable area is
// eroded away from walls/ledges, so link endpoints that were placed against the old mesh can end up
// hanging in the gap and the link silently never connects. That leaves whole spawn areas cut off.
//
// For each endpoint that isn't on the mesh, the tool searches for the mesh *away from the link's other
// end* (the side the endpoint belongs to), within a vertical window around the endpoint's own height,
// so it never jumps to the far side of the gap or to a floor above/below. After snapping it checks the
// two ends are not already joined by a short NavMesh path (which would make the link pointless) and
// leaves those for manual fixing.
//
//   Tools/NavMesh/Check Off-Mesh Links  - report only, changes nothing.
//   Tools/NavMesh/Snap Off-Mesh Links   - applies the fixes (undoable, marks scene dirty).
public static class OffMeshLinkSnapper
{
	// An endpoint closer than this to the mesh is considered attached and left alone.
	private const float AttachTolerance = 0.15f;

	// Max horizontal distance an endpoint may be moved.
	private const float MaxMove = 1.5f;

	// Step and probe radius used when searching away from the other end.
	private const float SearchStep = 0.1f;

	private const float ProbeRadius = 0.25f;

	// Accepted mesh height relative to the endpoint (stops snapping to a floor above or below).
	private const float MaxUp = 0.5f;

	private const float MaxDown = 1.0f;

	// After snapping, if the ends are joined by a mesh path shorter than
	// max(SameSideMinLength, SameSideFactor * linkLength) the link is crossing nothing useful.
	private const float SameSideMinLength = 4f;

	private const float SameSideFactor = 3f;

	private enum EndResult
	{
		Attached,
		Dropped,
		Moved,
		Failed
	}

	[MenuItem("Tools/NavMesh/Check Off-Mesh Links")]
	public static void CheckLinks()
	{
		Run(false);
	}

	[MenuItem("Tools/NavMesh/Snap Off-Mesh Links")]
	public static void SnapLinks()
	{
		Run(true);
	}

	private static void Run(bool apply)
	{
		if (NavMesh.CalculateTriangulation().vertices.Length == 0)
		{
			Debug.LogError("OffMeshLinkSnapper: no NavMesh is loaded. Open the level scene (with its NavMeshSurface) first.");
			return;
		}
		List<OffMeshLink> links = new List<OffMeshLink>();
		foreach (OffMeshLink link in Resources.FindObjectsOfTypeAll<OffMeshLink>())
		{
			// Scene objects only (includes links on inactive GameObjects), skip prefab assets.
			if (link != null && !EditorUtility.IsPersistent(link) && link.gameObject.scene.IsValid() && link.hideFlags == HideFlags.None)
			{
				links.Add(link);
			}
		}
		if (links.Count == 0)
		{
			Debug.Log("OffMeshLinkSnapper: no Off-Mesh Links in the open scene(s).");
			return;
		}
		// Switch every link off while testing, so paths only use the baked mesh itself.
		bool[] wasActivated = new bool[links.Count];
		for (int i = 0; i < links.Count; i++)
		{
			wasActivated[i] = links[i].activated;
			links[i].activated = false;
		}
		int ok = 0;
		int fixedCount = 0;
		int sameSide = 0;
		int failed = 0;
		NavMeshPath path = new NavMeshPath();
		HashSet<UnityEngine.SceneManagement.Scene> dirtyScenes = new HashSet<UnityEngine.SceneManagement.Scene>();
		try
		{
			for (int i = 0; i < links.Count; i++)
			{
				OffMeshLink link = links[i];
				string name = GetPath(link.transform);
				if (link.startTransform == null || link.endTransform == null)
				{
					failed++;
					Debug.LogWarning("[OffMeshLink FAIL] " + name + ": start or end transform not assigned.", link);
					continue;
				}
				Vector3 a = link.startTransform.position;
				Vector3 b = link.endTransform.position;
				Vector3 newA;
				Vector3 newB;
				float moveA;
				float moveB;
				EndResult ra = SnapEnd(a, b, out newA, out moveA);
				EndResult rb = SnapEnd(b, a, out newB, out moveB);
				string detail = "start " + Describe(ra, moveA) + ", end " + Describe(rb, moveB);
				if (ra == EndResult.Failed || rb == EndResult.Failed)
				{
					failed++;
					Debug.LogWarning("[OffMeshLink FAIL] " + name + ": couldn't find NavMesh on the correct side (" + detail + "). Fix by hand.", link);
					continue;
				}
				float linkLength = Vector3.Distance(newA, newB);
				float meshPath;
				if (MeshPathLength(newA, newB, path, out meshPath) && meshPath <= Mathf.Max(SameSideMinLength, SameSideFactor * linkLength))
				{
					sameSide++;
					Debug.LogWarning("[OffMeshLink SAME-SIDE] " + name + ": both ends are already joined by a " + meshPath.ToString("F1") + "m NavMesh path, so the link crosses nothing (" + detail + "). Not changed - check it by hand.", link);
					continue;
				}
				if (ra == EndResult.Attached && rb == EndResult.Attached)
				{
					ok++;
					continue;
				}
				fixedCount++;
				if (apply)
				{
					if (ra != EndResult.Attached)
					{
						Undo.RecordObject(link.startTransform, "Snap Off-Mesh Links");
						link.startTransform.position = newA;
					}
					if (rb != EndResult.Attached)
					{
						Undo.RecordObject(link.endTransform, "Snap Off-Mesh Links");
						link.endTransform.position = newB;
					}
					dirtyScenes.Add(link.gameObject.scene);
				}
				Debug.Log("[OffMeshLink " + (apply ? "FIXED" : "NEEDS FIX") + "] " + name + ": " + detail + ".", link);
			}
		}
		finally
		{
			for (int i = 0; i < links.Count; i++)
			{
				if (links[i] != null)
				{
					links[i].activated = wasActivated[i];
				}
			}
		}
		foreach (UnityEngine.SceneManagement.Scene scene in dirtyScenes)
		{
			EditorSceneManager.MarkSceneDirty(scene);
		}
		string summary = "OffMeshLinkSnapper " + (apply ? "(applied)" : "(check only)") + ": " + links.Count + " links - " + ok + " OK, " + fixedCount + (apply ? " fixed, " : " need fixing, ") + sameSide + " same-side, " + failed + " failed.";
		if (sameSide > 0 || failed > 0 || (!apply && fixedCount > 0))
		{
			Debug.LogWarning(summary);
		}
		else
		{
			Debug.Log(summary);
		}
	}

	// Finds where endpoint p should sit on the mesh. "other" is the link's opposite end.
	private static EndResult SnapEnd(Vector3 p, Vector3 other, out Vector3 result, out float moved)
	{
		result = p;
		moved = 0f;
		NavMeshHit hit;
		// Already on the mesh (horizontally) - at most drop it onto the surface.
		if (NavMesh.SamplePosition(p, out hit, AttachTolerance + MaxUp, NavMesh.AllAreas) && HorizontalDistance(hit.position, p) <= AttachTolerance && HeightOk(hit.position, p))
		{
			if (Vector3.Distance(hit.position, p) <= AttachTolerance)
			{
				return EndResult.Attached;
			}
			result = hit.position;
			moved = Vector3.Distance(result, p);
			return EndResult.Dropped;
		}
		// Search outwards, away from the other end (the side this endpoint belongs to).
		Vector3 away = p - other;
		away.y = 0f;
		away = (away.sqrMagnitude > 1e-6f) ? away.normalized : Vector3.zero;
		for (float t = 0f; t <= MaxMove + 0.001f; t += SearchStep)
		{
			Vector3 probe = p + away * t;
			if (NavMesh.SamplePosition(probe, out hit, ProbeRadius + MaxDown, NavMesh.AllAreas) && HorizontalDistance(hit.position, probe) <= ProbeRadius && HeightOk(hit.position, p))
			{
				result = hit.position;
				moved = Vector3.Distance(result, p);
				return EndResult.Moved;
			}
		}
		// Fallback: nearest mesh, as long as it doesn't move towards the other end.
		if (NavMesh.SamplePosition(p, out hit, MaxMove + MaxDown, NavMesh.AllAreas) && HorizontalDistance(hit.position, p) <= MaxMove && HeightOk(hit.position, p))
		{
			Vector3 delta = hit.position - p;
			delta.y = 0f;
			if (Vector3.Dot(delta, away) >= -0.2f)
			{
				result = hit.position;
				moved = Vector3.Distance(result, p);
				return EndResult.Moved;
			}
		}
		return EndResult.Failed;
	}

	private static bool MeshPathLength(Vector3 a, Vector3 b, NavMeshPath path, out float length)
	{
		length = 0f;
		if (!NavMesh.CalculatePath(a, b, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
		{
			return false;
		}
		Vector3[] corners = path.corners;
		for (int i = 1; i < corners.Length; i++)
		{
			length += Vector3.Distance(corners[i - 1], corners[i]);
		}
		return true;
	}

	private static bool HeightOk(Vector3 meshPoint, Vector3 endpoint)
	{
		float dy = meshPoint.y - endpoint.y;
		return dy <= MaxUp && dy >= -MaxDown;
	}

	private static float HorizontalDistance(Vector3 a, Vector3 b)
	{
		a.y = 0f;
		b.y = 0f;
		return Vector3.Distance(a, b);
	}

	private static string Describe(EndResult r, float moved)
	{
		switch (r)
		{
		case EndResult.Attached:
			return "ok";
		case EndResult.Dropped:
			return "dropped onto surface " + moved.ToString("F2") + "m";
		case EndResult.Moved:
			return "moved " + moved.ToString("F2") + "m";
		default:
			return "no mesh found";
		}
	}

	private static string GetPath(Transform t)
	{
		string path = t.name;
		while (t.parent != null)
		{
			t = t.parent;
			path = t.name + "/" + path;
		}
		return path;
	}
}
