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
   Rooms are found automatically by default. A **Baked GI Room** can guide discovery. For full control, follow
   the **Rooms** sample. List every room once under **Explicit Rooms**, using connected **Extensions** for
   irregular rooms. Fit the axis-aligned boxes to the inside walls. Uncovered space is exterior. The same
   renderer can cross several rooms. The builder splits charts and their padding by room, generating a
   render mesh only when needed. The Editor previews cut meshes from a local cache. Unity installs them
   in the player scene during the build. Keep both data files in source control. Run **Build Geometry**
   and **Bake** to upgrade an older explicit layout.
3. **Doors.** For a door that changes the light, add a **Baked GI Switch** where it stands (its opening, and a point inside
   the room behind it). In automatic mode press **Find Switches**. With explicit rooms add a **Portals** entry
   for each opening. Set **From**, **To** (or **To Exterior**) and **Door**. For a permanent passage use
   **Passage** instead, with a bottom-centre transform facing the destination, width, height and wall depth.
   Build Geometry and Bake again. Drive the switch's `Open` from 0 (closed) to 1 (open) to blend lighting.
4. **Lights.** A baked light is on at the colour and intensity it had when you baked, or off: only its enabled state is read
   every frame, and changing its colour or intensity changes the direct light (URP's) and not the bounced light until you bake
   again. A sun may move freely. Keep it in
   Mode Mixed: the bounced light is baked, the direct light is URP's.
   Moving and small objects are lit by the room they are in. A renderer's **Anchor Override** gives another point to take
   that from, as a door's face does that looks into the room before it.
5. **Shadows.** The bake also traces which surfaces each baked point and spot lamp sees (**Shadow Masks** on the volume),
   so their light stops at walls and shut doors with no shadow map. Turn a lamp's own shadows on only if moving objects
   should cast them. Give each lamp a range no longer than it needs: at most four may reach the same 2 x 2 m of surface, and
   the bake reports an error where more do. A baked lamp must not move. For lamp shadows of moving objects only, turn on
   **Light Layers** in the URP asset and set the volume's **Moving Shadow Layer** to an unused rendering layer: in play mode
   the volume puts what is not in its bake on that layer. Give shadows to as few lamps as you can: each costs frame time,
   and soft ones the most.
   A light the player carries, such as a flashlight or a candle, stays Realtime. Turn its shadows on, or it shines
   through walls and shut doors; its shadows also need **Cast Shadows** under Additional Lights on the URP asset. For bounced light, add **Rendering > Baked GI Bounce Light** to it: the room it is in
   gets an even fill from the light's intensity, the room's size and its surface colours, scaled by the light's
   **Indirect Multiplier**. It does not pass through doorways, and has no direction. Bake again after updating the
   package: an older bake does not load.
6. **Sun and moon.** They have no masks: turn their shadows on. As Mixed lights they also give baked bounce light, which
   holds for the direction they were baked in. Make day and night two directional lights of their own and switch them as
   you like: a Mixed light is baked whether it is on or off, in the direction it has when you press Bake. To leave one out,
   set its Mode to Realtime.
7. **Cost.** The bake logs what the rooms' light takes. A room that several switched doors change is stored once per
   combination of them, twice as often for each further door.

The **Rooms** sample is a scene of seven rooms, two doors and three lamps.
