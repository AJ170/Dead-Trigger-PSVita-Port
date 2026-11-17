using UnityEngine;
using UnityEngine.AI;

// Tracks where the player is on the navmesh, plus a "last known good" position: the most recent
// player position known to be reachable from the main navmesh (where zombies spawn and walk).
//
// When the player stands somewhere zombies can't path to (off the navmesh, or on a disconnected
// navmesh island), spawn checks and zombie chase logic use the last known good position instead.
public static class PlayerNavTracker
{
	// How often the player's connectivity is re-evaluated (one path solve at most per interval).
	private const float UpdateInterval = 0.5f;

	// Search radius used to snap the player onto the navmesh.
	private const float PlayerSampleRadius = 3f;

	// If the player is this close to the last good position, skip the path solve.
	private const float SameSpotDistance = 1f;

	private static NavMeshPath s_Path;

	private static int s_AreaMask;

	private static bool s_AreaMaskInitialized;

	private static float s_NextUpdateTime;

	private static float s_LastUpdateTime;

	private static bool s_HasPlayerNavPos;

	private static Vector3 s_PlayerNavPos;

	private static bool s_HasLastGood;

	private static Vector3 s_LastGood;

	private static bool s_PlayerConnected;

	// Navmesh areas a spawned enemy can walk on (ComponentEnemy.Activate strips WalkOnlyWhenSpawn).
	public static int AreaMask
	{
		get
		{
			if (!s_AreaMaskInitialized)
			{
				s_AreaMask = NavMesh.AllAreas;
				int area = NavMesh.GetAreaFromName("WalkOnlyWhenSpawn");
				if (area >= 0)
				{
					s_AreaMask &= ~(1 << area);
				}
				s_AreaMaskInitialized = true;
			}
			return s_AreaMask;
		}
	}

	// True if the player is currently on the navmesh and connected to the last good position.
	public static bool PlayerReachable
	{
		get
		{
			Refresh();
			return s_PlayerConnected;
		}
	}

	public static void Reset()
	{
		s_NextUpdateTime = 0f;
		s_LastUpdateTime = 0f;
		s_HasPlayerNavPos = false;
		s_HasLastGood = false;
		s_PlayerConnected = false;
	}

	// The navmesh position zombies should path towards: the player if reachable, otherwise
	// the last known good position. Returns false if neither is known yet.
	public static bool TryGetTargetPosition(out Vector3 Pos)
	{
		Refresh();
		if (s_PlayerConnected)
		{
			Pos = s_PlayerNavPos;
			return true;
		}
		if (s_HasLastGood)
		{
			Pos = s_LastGood;
			return true;
		}
		// Nothing confirmed yet - fall back to the player's raw navmesh position if we have one.
		Pos = s_PlayerNavPos;
		return s_HasPlayerNavPos;
	}

	// Where a zombie chasing Target should walk to. Only redirects when Target is the player
	// and the player is currently unreachable. UsingFallback tells the caller which it got.
	public static Vector3 GetChasePosition(AgentHuman Target, out bool UsingFallback)
	{
		UsingFallback = false;
		if (Target == null)
		{
			return Vector3.zero;
		}
		if (Player.Instance == null || Target != Player.Instance.Owner)
		{
			return Target.Transform.position;
		}
		Refresh();
		if (!s_PlayerConnected && s_HasLastGood)
		{
			UsingFallback = true;
			return s_LastGood;
		}
		return Target.Transform.position;
	}

	// Called by the spawn system when a full path from a spawn point to Pos was found. That proves
	// Pos is on the main navmesh, so it becomes the last known good position.
	public static void ReportReachable(Vector3 Pos)
	{
		s_LastGood = Pos;
		s_HasLastGood = true;
		if (s_HasPlayerNavPos && (s_PlayerNavPos - Pos).sqrMagnitude < 0.01f)
		{
			s_PlayerConnected = true;
		}
	}

	private static void Refresh()
	{
		float now = Time.timeSinceLevelLoad;
		if (now < s_LastUpdateTime)
		{
			// Level was reloaded since the last update.
			Reset();
		}
		if (now < s_NextUpdateTime)
		{
			return;
		}
		s_NextUpdateTime = now + UpdateInterval;
		s_LastUpdateTime = now;
		if (s_Path == null)
		{
			s_Path = new NavMeshPath();
		}
		NavMeshHit hit;
		if (Player.Instance == null || Player.Instance.Owner == null || !NavMesh.SamplePosition(Player.Instance.Owner.Transform.position, out hit, PlayerSampleRadius, AreaMask))
		{
			// Player is off the navmesh (or not spawned yet).
			s_PlayerConnected = false;
			return;
		}
		s_PlayerNavPos = hit.position;
		s_HasPlayerNavPos = true;
		if (!s_HasLastGood)
		{
			// First time on the navmesh this level (normally the player spawn) - assume it's good.
			s_LastGood = s_PlayerNavPos;
			s_HasLastGood = true;
			s_PlayerConnected = true;
			return;
		}
		if ((s_PlayerNavPos - s_LastGood).sqrMagnitude < SameSpotDistance * SameSpotDistance)
		{
			s_PlayerConnected = true;
			s_LastGood = s_PlayerNavPos;
			return;
		}
		// Path from the good position to the player (the direction zombies travel, so one-way
		// off-mesh links are respected).
		if (NavMesh.CalculatePath(s_LastGood, s_PlayerNavPos, AreaMask, s_Path) && s_Path.status == NavMeshPathStatus.PathComplete)
		{
			s_PlayerConnected = true;
			s_LastGood = s_PlayerNavPos;
		}
		else
		{
			s_PlayerConnected = false;
		}
	}
}
