#ifndef DT_LIGHTMAP_INCLUDED
#define DT_LIGHTMAP_INCLUDED

// How bright the levels' baked lighting is: light = DT_LIGHTMAP_SCALE x the lightmap texel.
// Every lightmapped level shader reads this, on PC and Vita alike.
//
// The lightmaps are the original game's, read raw (Unity's DecodeLightmap() takes a square root on the Vita, which
// turned orange beige). 2 x is what the original 1.0 and 2.0.2 shaders use. Footage and a phone screenshot of the game
// (ulicka_night's spawn) have walls about half that bright, and 1 x and 1.5 x were tried on the Vita, but the user
// chose the shaders' 2 x (strecha's interior was too dark at 1 x).
#define DT_LIGHTMAP_SCALE 2.0

// How bright the light-probe-lit things are (zombies, the player's weapons and arms, movable props): their lit colour,
// before fog, times DT_PROBE_SCALE. Their lighting was set against the original's 2 x lightmaps, so this keeps that
// balance with the levels: at DT_LIGHTMAP_SCALE 1 the levels are half the original and so are they.
#define DT_PROBE_SCALE (DT_LIGHTMAP_SCALE * 0.5)

#endif
