# Baked GI

`com.acurati.baked-gi`

Global illumination for static interiors, baked in the Editor and played back by the player without tracing a ray. The
light is baked per light, room and state of the doors, so lights switch on and off and doors open and close at runtime, and
the light follows. Any number of lights, doors and rooms can be baked; each light is stored only for the rooms it reaches. It is [Traced Surface GI](../traced-surface-gi/README.md) cut down to what a bake needs: one detail
level, one probe per room, nothing traced at runtime. See [its design document](../../Docs/baked-gi/design.md).

## Install

Add it to a project's `Packages/manifest.json`:

```json
"com.acurati.baked-gi": "https://github.com/fresolina/unity-starter-kit.git?path=/packages/baked-gi"
```

Requires Unity 6000.7, URP 17.7 and a platform with compute shaders.

## Quick start

1. **Static geometry.** Renderers with the static flag **Contribute Global Illumination** and lightmap UVs get texels, at
   the volume's **Texel Size** times each renderer's **Scale In Lightmap**. Give the receivers' materials the shader
   **Baked GI/Lit** (URP Lit, same properties).
2. **Volume.** Add a **Baked GI Volume** to a GameObject and size its box around the area. **Build Geometry** (in the
   background), then set the lights to bake to Mode **Mixed** and press **Bake**. Both write assets next to the scene.
3. **Doors.** For a door that changes the light, add a **Baked GI Switch** where it stands (its opening, and a point inside
   the room behind it), press **Find Switches** on the volume, then Build Geometry and Bake again. Drive `Open` from 0
   (closed) to 1 (open) from your door's script: the light blends between the two baked states.
4. **Lights.** A baked light's enabled state, colour and intensity are read every frame: change them freely. Keep it in
   Mode Mixed: the bounced light is baked, the direct light is URP's.
5. **Shadows.** The bake also traces which surfaces each baked light sees (**Shadow Masks** on the volume), lamps and suns,
   so their light stops at walls, roofs and shut doors with no shadow map. Turn a light's own shadows on only if moving
   objects should cast them. Give each lamp a range no longer than it needs: at most four may reach the same 2 x 2 m of
   surface, and the bake reports an error where more do. A baked lamp must not move. A sun may turn, as with a day cycle:
   its baked shadows and bounce stay as baked, so turn its own shadows off or you see two sets.
   For shadows from moving objects only, turn on **Light Layers** in the URP asset, set the volume's **Moving Shadow
   Layer** to an unused rendering layer, and turn shadows on for the lights that should cast them. The volume puts what is
   not in its bake on that layer. Give shadows to as few lamps as you can: each costs frame time, and soft ones the most.
6. **Day and night.** Make each a directional light of its own in Mode Mixed, and switch them by their GameObjects or fade
   their intensities (at bake time the Light component must be enabled; its object may be inactive). The sky's baked light
   follows the scene's ambient light, which is yours to change with them.
7. **Cost.** The bake logs what the rooms' light takes. A room that several switched doors change is stored once per
   combination of them, twice as often for each further door.

The **Rooms** sample is a scene of seven rooms, two doors and three lamps.
