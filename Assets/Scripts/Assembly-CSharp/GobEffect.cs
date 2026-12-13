using UnityEngine;

// A vomit zombie's hit (AgentHuman, weapon VomitGreen) splatters green goo over the player's screen,
// and swiping the touch screen wipes it off (ComponentPlayer.ActionCleanGob -> CleanGob). The
// original drew it with the WaterDroplets simulation, which the Vita port removed, so it showed
// nothing. It now puts goo blobs on the ScreenDrops HUD rain overlay, like GobEffectBlood does for
// the final mission's poison: the sheen shader below Ultra, the refraction image effect on Ultra.
[AddComponentMenu("Weapons/GobEffect")]
public class GobEffect : MonoBehaviour
{
	[Tooltip("Goo colour. Alpha = strength: how opaque the blobs are, and on Ultra how strongly they tint the view")]
	public Color m_GooColor = new Color(0.38f, 0.62f, 0.12f, 0.75f);

	[Tooltip("Blobs per vomit hit")]
	public int m_BlobsPerHit = 8;

	[Tooltip("How far a hit's blobs scatter, as a fraction of the screen")]
	public float m_SplashSpread = 0.5f;

	[Tooltip("Blob width range (x = min, y = max), in screen-drop units: 0.26 is the biggest rain drop")]
	public Vector2 m_BlobSize = new Vector2(0.08f, 0.24f);

	[Tooltip("Blob lifetime range in seconds (x = min, y = max), unless wiped off sooner")]
	public Vector2 m_BlobDuration = new Vector2(6f, 9f);

	[Tooltip("How fast blobs slide down the screen (x = min, y = max). Rain drops do roughly 0.2 to 0.45")]
	public Vector2 m_BlobSlideSpeed = new Vector2(0.02f, 0.06f);

	[Tooltip("How far around the finger a swipe wipes, in screen-drop units")]
	public float m_WipeRadius = 0.08f;

	// gobNormPos is 0..1 screen coordinates, as AgentHuman passes it.
	public void SpawnGob(Vector2 gobNormPos)
	{
		ScreenDrops drops = ScreenDrops.EnsureInstance();
		if (drops == null)
		{
			return;
		}
		float half = m_SplashSpread * 0.5f;
		Vector2 pos = default(Vector2);
		for (int i = 0; i < m_BlobsPerHit; i++)
		{
			pos.x = gobNormPos.x + Random.Range(0f - half, half);
			pos.y = gobNormPos.y + Random.Range(0f - half, half);
			if (pos.x < 0f || pos.x > 1f || pos.y < 0f || pos.y > 1f)
			{
				continue;
			}
			drops.SpawnGoo(pos * 2f - Vector2.one, Random.Range(m_BlobSize.x, m_BlobSize.y), Random.Range(m_BlobDuration.x, m_BlobDuration.y), Random.Range(m_BlobSlideSpeed.x, m_BlobSlideSpeed.y), m_GooColor);
		}
	}

	// Called for every touch update (ComponentPlayer.ActionCleanGob). gobNormPos is the finger in
	// 0..1 screen coordinates with y = 0 at the top; normDelta is its move since the last update as
	// a fraction of the screen, with +y up. Returns true if there was goo on screen to wipe.
	public bool CleanGob(Vector2 gobNormPos, Vector2 normDelta)
	{
		ScreenDrops drops = ScreenDrops.Instance;
		if (drops == null)
		{
			return false;
		}
		// To ScreenDrops NDC (+y = top of the screen).
		Vector2 pos = new Vector2(gobNormPos.x * 2f - 1f, 1f - gobNormPos.y * 2f);
		Vector2 delta = normDelta * 2f;
		// Step back along the swipe so a fast flick doesn't jump over blobs.
		int steps = 1 + (int)(delta.magnitude / Mathf.Max(m_WipeRadius, 0.01f));
		bool anyGoo = false;
		for (int i = 0; i < steps; i++)
		{
			anyGoo |= drops.WipeGoo(pos - delta * ((float)i / (float)steps), m_WipeRadius);
		}
		return anyGoo;
	}
}
