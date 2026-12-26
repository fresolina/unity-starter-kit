# Changelog

## 1.0.0 (2026-12-26)


### Features

* add baked-gi, global illumination baked in the Editor ([0bc88bd](https://github.com/fresolina/unity-starter-kit/commit/0bc88bde1dcb8f1b10b0a0eb72c287673a1a6a00))
* add Texel Linked Realtime GI, bounced light from lights that move and through doors that swing ([#70](https://github.com/fresolina/unity-starter-kit/issues/70)) ([b6bacdd](https://github.com/fresolina/unity-starter-kit/commit/b6bacddd0e7cc9f84c932f131056bae01da8a2e1))
* Baked gi optimizations ([#63](https://github.com/fresolina/unity-starter-kit/issues/63)) ([0221412](https://github.com/fresolina/unity-starter-kit/commit/0221412dbbf514b1dce406f74b2c311210cd5e84))
* baked-gi bakes shadow masks for the sun too, so it stops at roofs and shut doors ([6be7fd1](https://github.com/fresolina/unity-starter-kit/commit/6be7fd11efd48a457dca71044f34b039f0723745))
* baked-gi bakes shadow masks, so lamps stop at walls and shut doors ([2a2a27f](https://github.com/fresolina/unity-starter-kit/commit/2a2a27f38898df77b23def0ad09bf517975a84ac))
* baked-gi can draw only moving objects into the baked lights' shadow maps ([8964c63](https://github.com/fresolina/unity-starter-kit/commit/8964c632d85dcc816d33704998c68105d2105773))
* baked-gi gives a carried light bounced light in the room it is in ([7e4bca3](https://github.com/fresolina/unity-starter-kit/commit/7e4bca30efce36f97c4fb7f742d946a07520c57c))
* baked-gi keeps a sun's baked shadows when it turns, as in a day cycle ([b9d4e5c](https://github.com/fresolina/unity-starter-kit/commit/b9d4e5cdfcb8b42d650a241190946af1b4686c9d))
* baked-gi lets a scene state its rooms with Baked GI Room boxes ([ac788cf](https://github.com/fresolina/unity-starter-kit/commit/ac788cf56aefe3123e1779a22dae99e5fdeb1c2d))
* baked-gi lights an object from the room its Anchor Override is in ([ac1a6f4](https://github.com/fresolina/unity-starter-kit/commit/ac1a6f46bee1a1c9a1bbe57780fc191bc16baefb))
* baked-gi stores light per room, with no limit on lamps, doors or rooms ([4fe601d](https://github.com/fresolina/unity-starter-kit/commit/4fe601df56b68711c8d9b0e1f5b44d569d9d1668))
* Playground's cabin has a cellar under a hatch in its floor, and a garden shed outside ([#98](https://github.com/fresolina/unity-starter-kit/issues/98)) ([503e785](https://github.com/fresolina/unity-starter-kit/commit/503e785109bffa6eb0bf714b9e1ec27d7e8bb1f7))
* playground2 cabin ([#60](https://github.com/fresolina/unity-starter-kit/issues/60)) ([b116b2a](https://github.com/fresolina/unity-starter-kit/commit/b116b2ac92cbdf41522cdf83e04c2f21ff4e807c))


### Bug Fixes

* Baked GI no longer stops a release web player when loading its bake ([#68](https://github.com/fresolina/unity-starter-kit/issues/68)) ([5e2d2f3](https://github.com/fresolina/unity-starter-kit/commit/5e2d2f32bbef72b4b5a58f12ee9d681589a5b3cc))
* baked-gi bakes Mixed lights that are switched off, such as a moon by day ([c09f412](https://github.com/fresolina/unity-starter-kit/commit/c09f4124464f74341a40816d54a9cbc5af8807b3))
* baked-gi can bake a volume that has no rooms ([6098807](https://github.com/fresolina/unity-starter-kit/commit/6098807c4efc28a431b38363283c2dc84a2055b2))
* baked-gi no longer gives objects close to a wall the light of the outdoors ([7416a1a](https://github.com/fresolina/unity-starter-kit/commit/7416a1adb965116883c212c6bf696ba01ce18b1a))
* baked-gi no longer lights a room's corner with the light from outside ([dde3a30](https://github.com/fresolina/unity-starter-kit/commit/dde3a30b507f80e53c38e611ffaf7ac7e5e497fe))
* **baked-gi:** cellar door gi sun shadow ssr ([#57](https://github.com/fresolina/unity-starter-kit/issues/57)) ([13c8110](https://github.com/fresolina/unity-starter-kit/commit/13c811085ba5630761e77916716e6f6528a0c73c))


### Changed

* baked-gi no longer bakes shadow masks for suns, which keep realtime shadows ([ecc3558](https://github.com/fresolina/unity-starter-kit/commit/ecc3558bda45972d32abd6391f3e9e83d08b7384))
* fewer GI systems, Texel Linked Realtime GI and Baked GI are left ([#73](https://github.com/fresolina/unity-starter-kit/issues/73)) ([9652173](https://github.com/fresolina/unity-starter-kit/commit/96521738ae9cdc018dc6ac3146138f70e45cd214))
* Remake Playground2 cellar house into stone cellar ([#58](https://github.com/fresolina/unity-starter-kit/issues/58)) ([98aecbd](https://github.com/fresolina/unity-starter-kit/commit/98aecbd3660809c6e0939d5c8f0ffc710ac2c416))

## Changelog
