# Better contact shadows in URP: back faces, and no hidden bias

If you have ever put a box on a floor in URP and looked closely at the line where the sun's light ends and the box's shadow
begins, you have probably met one of two problems. Turn the shadow bias up and the shadow lets go of the box: a sliver of
lit floor shows between the box and its shadow. Turn it down and the floor starts to look like corduroy (shadow acne).
This post explains why URP makes you choose, and the two changes to the shadow caster pass that let us have neither. It is
what the *Baked GI* package's `BakedGiLit` shader does, and what *Traced Surface GI*'s did before it was removed.

All images are 1280 × 720 renders from the Unity Editor (Unity 6, URP 17.7, the demo's "Desktop" pipeline asset: 2048
shadow map, four cascades, 100 m shadow distance). Scene: a 1 × 1 × 1 m box on a 60 m ground slab, one soft-shadowed
directional light, 30° above the horizon, both materials Smoothness 0. The sun runs towards +x +z, so a corner of the box
is where light ends and shadow begins.

## Why shadow acne happens, and what bias costs

A shadow map stores, for each texel, the depth of the nearest surface the light sees. A lit pixel on that same surface is
compared with that depth and should come out *equal*. It does not quite: the map is sampled at a texel, the surface is
tilted across it, and the depth is quantised. So some pixels come out slightly *behind* their own surface and shade
themselves. That is acne.

The standard cure is bias: push the stored depth away from the light by a little. Every bias has the same price. Whatever
you push by is also the distance a real contact has to be, before it is seen as one. A shadow that should start where the
box meets the floor starts that far later.

URP has three knobs you can see (the light's **Depth Bias** and **Normal Bias**, and the pipeline asset's equivalents), and
one you cannot.

## The hidden one

Around every shadow slice, URP's `ShadowUtils` calls `SetGlobalDepthBias(1.0f, 2.5f)`: a constant of 1 and a
*slope-scaled* bias of 2.5. It is in no setting and no Inspector. Setting both of your own biases to 0 does not turn it off.
The slope part moves a surface that is hit at a grazing angle further from the light by a couple of texels. That is the
bias that hides acne in stock URP, and it is also why a shadow that should start exactly at a contact starts a few
millimetres to centimetres off it (a texel is 4 mm in the nearest cascade here and many centimetres in the far ones).

Setting the light's biases to 0 therefore only removes the part you can see, and the shader's pass keeps the rest.

## What we changed

The `ShadowCaster` pass of our copy of Lit does two things, which only work together:

1. **It cancels URP's hidden bias.** `Offset` in a shader pass *adds* to the global one, so the pass declares
   `Offset -2.5, -1` (the exact opposite of the slope 2.5 and constant 1) and the net bias is zero. The values come from
   globals, so the same pass falls back to URP's own when the package is not lighting the scene.
2. **It draws back faces into the shadow map instead of front faces.** (For the sun the pass draws both sides, see the
   extras below; the back faces give the contact shadows.) For a lit surface, the nearest
   thing the light sees is no longer the surface itself, but the far side of the object it belongs to: the floor's
   underside, the box's dark faces. The pixel compares against a depth *behind* it by the thickness of its object, not
   against itself. There is nothing to tie, so nothing needs a bias to break the tie.

   The cost is paid at the contact: a back face of the box, its dark side, meets the floor exactly at the floor's own
   depth. With no bias the shadow therefore starts **exactly** where the box touches the floor, which is what we wanted.

Cancelling the bias *without* switching to back faces does not work. It gives acne everywhere (the last figure below).
Switching to back faces *without* cancelling it works, but leaves the hidden offset, and with it the detached shadows.

### The little extras that make it hold up

- Two surfaces that meet at a corner are the same distance from the light, so a hairline of sun can slip through the join. For
  the sun the pass also draws front faces, moved 3 cm and five texels of their slope *away* from the light, as a backstop
  behind the join. A wall thinner than 3 cm has no backstop; 8 cm worked.
- Where a texel is larger than 12.5 mm (the far cascades) the back faces are also moved away by the excess, or a thin
  floor's underside, less than a texel behind its top, stripes the floor.
- A mesh with no far side (a plane, a single-sided mesh) casts nothing from a lamp. Give its renderer **Cast Shadows: Two
  Sided**.
- Point and spot lights draw back faces only, with three texels of slope bias kept: without it a lamp shows a bright line along
  the foot of a thin wall.

## Before and after: where the light ends and the shadow starts

Looking straight down on the corner of the box where the sun's light ends and its shadow begins (the white-grey ground is
lit; the blue-grey is shadow; the dark red strip is the box's side). Camera 6 m above the ground, 0.3 m across.

| Stock URP Lit, light bias 1 / 1 (URP's default) | Back faces, URP's hidden bias cancelled, bias 0 / 0 |
| --- | --- |
| ![Stock, default bias](images/edge-top6_sun30_A_urp_default.png) | ![Back faces](images/edge-top6_sun30_C_back_faces.png) |

The tip of the shadow, where it meets the box's side, stops a little short of the box's corner with stock URP, with a
sawtooth edge (a stair of lit texels); with back faces it runs closer to the corner. I did not measure the gap: by eye it is
a few millimetres here. The same corner at 3 m, where a texel is smaller, looks nearly the same in both: the cost of bias is the
texel, and it grows with distance.

Stock URP with the light's biases at **0 / 0** (but with the hidden bias still on) gets the corner right, and shows a faint
diagonal ripple over the whole lit floor and the top of the box instead:

| Stock URP Lit, light bias 0 / 0 |
| --- |
| ![Stock, zero bias](images/edge-top6_sun30_B_urp_zero.png) |

### Along the foot of the box

Looking along the side of the box from the lit side, a low telephoto view of the foot of the dark face (6 m away, 30° above
the ground). In the stock render the floor along the foot of the dark side is lit for a long way before the shadow reaches it.
With back faces the shadow comes up against the foot of the box much sooner.

| Stock URP Lit, light bias 1 / 1 | Back faces, hidden bias cancelled, 0 / 0 |
| --- | --- |
| ![Stock, default bias](images/edge-side6_sun30_A_urp_default.png) | ![Back faces](images/edge-side6_sun30_C_back_faces.png) |

(The bands further out are the soft filter at the shadow's edge at this distance, in both.)

## Settings that avoid acne

These are what the back-face pass was built around and measured with. Acne is open ground the sun lights *less* than it
should, as a share of the pixels darker than 0.85 × the median of the ground, over a 7-step sweep of sun elevations:

| Sun elevation | 3° | 5° | 8° | 12° | 20° | 35° | 60° |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Stock Lit, bias 1 / 1 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| Stock Lit, bias 0 / 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 |
| Front faces, hidden bias cancelled, 0 / 0 | 0 | 0 | 0 | 0 | 0 | **0.8 %** | **5.3 %** |
| **Back faces, hidden bias cancelled, 0 / 0** | 0 | 0 | 0 | 0 | 0 | 0 | 0 |

(The test is crude: it misses the faint ripple the zero-bias stock render has in the figure above, and a high sun is
where plain cancellation fails most.)

<table><tr>
<td><b>Front faces, bias cancelled, 0 / 0</b> (sun 12°)<br><img src="images/acne12_D_front_cancelled.png"></td>
<td><b>Back faces, bias cancelled, 0 / 0</b> (sun 12°)<br><img src="images/acne12_C_back_faces.png"></td>
</tr></table>

The recipe:

| Setting | Value | Why |
| --- | --- | --- |
| Light **Depth Bias**, **Normal Bias** | **0, 0** | The pass has no tie to break. Any bias moves the shadow's start off its caster. If you use the pipeline asset's values (**Use Pipeline Settings**), set those to 0. |
| Caster pass | back faces, URP's `Offset` cancelled | The two changes above. |
| **Soft Shadows** (pipeline asset) | **Low**; Medium at most | High's wide taps compare against the pixel's own depth and show a thin lit line under a roof or slab that the sun meets at a few degrees. Low had no such leak in our tests (High 717 bright pixels, Medium 238, Low 0). |
| **Cascades** | 4, with a small first one (2 m, 4 m, 8 m of 100 m in the demo) | A texel is the size of a cascade over its resolution, and bias error scales with it. Keep the first one small. |
| **Shadow resolution** | 2048 | 4096 helps the far cascades if you can afford it. |
| Light **Shadow Near Plane** | 10 m for a low sun, not URP's 0.2 | A low sun with a long wall leaves part of the wall outside the cascade volume, and a bright wedge shows on the floor beside it. |
| Casters | closed, solid, at least about 8 to 10 cm thick | Back faces need a far side. A plane or one-sided mesh needs **Cast Shadows: Two Sided**. |

If you cannot change the shader and stay on stock URP Lit, leave the light's biases at their defaults rather than 0: the figure
above shows what zero costs. We did not tune the stock values, so treat the default as a starting point.

## What is not proven here

- The corner differences are millimetres, in a scene built to show them, with a telephoto camera. We saw them clearly only
  from the middle cascades up. A pair of renders at a far cascade (10 m and 20 m, a texel of several centimetres) were
  dominated by the soft filter's banding in both and are not shown.
- A top-down comparison against the exact analytic shadow of the box was tried and dropped: our script mis-registered the
  two images, so its numbers meant nothing.
- One sun direction in each of the shots (30°, azimuth 45°). The package's own tests ran many more, and are in
  `Docs/traced-surface-gi/design.md`, last in commit d79c7fa (the leak sweep, the backstop and the base-of-wall sections), with the measurements
  behind the numbers quoted above.
- GPU cost of the front-face backstop is in `Docs/traced-surface-gi/performance.md` there.
