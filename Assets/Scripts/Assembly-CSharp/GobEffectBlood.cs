using UnityEngine;

// The final mission's poison gas (bunkr_2b, "GobBloodEffect": a scripted event turns the object on
// and SpawnGobEffectBlood calls SpawnBlood every 1.5 s from then on). The original drew it with the
// WaterDroplets simulation, which the Vita port removed, so the poison showed nothing on screen.
// It now puts goo blobs on the ScreenDrops HUD rain overlay: the sheen shader below Ultra, the
// refraction image effect on Ultra.
[AddComponentMenu("Weapons/GobEffectBlood")]
public class GobEffectBlood : MonoBehaviour
{
	[Tooltip("Goo colour. Alpha = strength: how opaque the blobs are, and on Ultra how strongly they tint the view")]
	public Color m_GooColor = new Color(0.85f, 0.16f, 0.24f, 0.7f);

	[Tooltip("Blobs per splash (one splash every 1.5 s)")]
	public int m_BlobsPerSplash = 4;

	[Tooltip("How far a splash's blobs scatter, as a fraction of the screen")]
	public float m_SplashSpread = 0.5f;

	[Tooltip("Blob width range (x = min, y = max), in screen-drop units: 0.26 is the biggest rain drop")]
	public Vector2 m_BlobSize = new Vector2(0.1f, 0.28f);

	[Tooltip("Blob lifetime range in seconds (x = min, y = max)")]
	public Vector2 m_BlobDuration = new Vector2(4f, 6f);

	[Tooltip("How fast blobs slide down the screen (x = min, y = max). Rain drops do roughly 0.2 to 0.45")]
	public Vector2 m_BlobSlideSpeed = new Vector2(0.01f, 0.04f);

	// bloodNormPos is 0..1 screen coordinates, as SpawnGobEffectBlood passes it.
	public void SpawnBlood(Vector2 bloodNormPos)
	{
		ScreenDrops drops = ScreenDrops.EnsureInstance();
		if (drops == null)
		{
			return;
		}
		float half = m_SplashSpread * 0.5f;
		Vector2 pos = default(Vector2);
		for (int i = 0; i < m_BlobsPerSplash; i++)
		{
			pos.x = bloodNormPos.x + Random.Range(0f - half, half);
			pos.y = bloodNormPos.y + Random.Range(0f - half, half);
			if (pos.x < 0f || pos.x > 1f || pos.y < 0f || pos.y > 1f)
			{
				continue;
			}
			// 0..1 -> NDC. Splash centres are random, so which way y runs doesn't matter here.
			drops.SpawnGoo(pos * 2f - Vector2.one, Random.Range(m_BlobSize.x, m_BlobSize.y), Random.Range(m_BlobDuration.x, m_BlobDuration.y), Random.Range(m_BlobSlideSpeed.x, m_BlobSlideSpeed.y), m_GooColor);
		}
	}
}
