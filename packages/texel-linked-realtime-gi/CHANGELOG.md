# Changelog

## 1.0.0 (2026-12-26)


### Features

* add Texel Linked Realtime GI, bounced light from lights that move and through doors that swing ([#70](https://github.com/fresolina/unity-starter-kit/issues/70)) ([b6bacdd](https://github.com/fresolina/unity-starter-kit/commit/b6bacddd0e7cc9f84c932f131056bae01da8a2e1))
* Playground's cabin has a cellar under a hatch in its floor, and a garden shed outside ([#98](https://github.com/fresolina/unity-starter-kit/issues/98)) ([503e785](https://github.com/fresolina/unity-starter-kit/commit/503e785109bffa6eb0bf714b9e1ec27d7e8bb1f7))


### Bug Fixes

* daylight changes evenly however short the day, doors no longer glow in dark rooms, and fires in Playground no longer shine through walls ([#93](https://github.com/fresolina/unity-starter-kit/issues/93)) ([97b8e25](https://github.com/fresolina/unity-starter-kit/commit/97b8e2551f7b0d0f7415deac36ba11f2be2c2fa7))
* edges half hidden behind something no longer turn black after some bakes ([#97](https://github.com/fresolina/unity-starter-kit/issues/97)) ([87a5941](https://github.com/fresolina/unity-starter-kit/commit/87a5941c74f95b88ed779f2643f2e9840c4da536))
* things carried through a doorway no longer glow in a dark room, and each side is lit by the room it faces ([#94](https://github.com/fresolina/unity-starter-kit/issues/94)) ([163f833](https://github.com/fresolina/unity-starter-kit/commit/163f833af2fc236e811977a430716e2f46cc258c))
* things in a shallow closet are lit by it and not by the sky, and the volume says when its bake is too old ([#95](https://github.com/fresolina/unity-starter-kit/issues/95)) ([3ae4713](https://github.com/fresolina/unity-starter-kit/commit/3ae471344327ae182d0557215d3d54f9d27809ad))


### Changed

* fewer GI systems, Texel Linked Realtime GI and Baked GI are left ([#73](https://github.com/fresolina/unity-starter-kit/issues/73)) ([9652173](https://github.com/fresolina/unity-starter-kit/commit/96521738ae9cdc018dc6ac3146138f70e45cd214))
* Texel Linked GI bakes the same file every time, and asks for a new bake only when the scene has changed ([#81](https://github.com/fresolina/unity-starter-kit/issues/81)) ([b5288b9](https://github.com/fresolina/unity-starter-kit/commit/b5288b9827abbaf15d82953d9f0e18ad7db3e354))
* Texel Linked GI bakes three times faster, and per pixel Procedural Materials read its light ([#84](https://github.com/fresolina/unity-starter-kit/issues/84)) ([d0c7e9c](https://github.com/fresolina/unity-starter-kit/commit/d0c7e9c9e9d7acf29a756488ce7c0dc6d80aba56))
* Texel Linked GI draws the sun finely enough for window trim and shelves ([#80](https://github.com/fresolina/unity-starter-kit/issues/80)) ([46efeb2](https://github.com/fresolina/unity-starter-kit/commit/46efeb221a982bf6bdcfbed487e70105ce85aa07))
* Texel Linked GI keeps a mesh's faces apart in the light map, which ends streaks and patches of stray light ([#76](https://github.com/fresolina/unity-starter-kit/issues/76)) ([0b64e2f](https://github.com/fresolina/unity-starter-kit/commit/0b64e2fdd378efb9dfe0fe69c65c13de414724ac))
* Texel Linked GI lights URP Lit, Shader Graph and other materials that read lightmaps ([#83](https://github.com/fresolina/unity-starter-kit/issues/83)) ([bf79d0c](https://github.com/fresolina/unity-starter-kit/commit/bf79d0caacb0472fe05c70315a53e1fbe498cd41))
* Texel Linked GI settles while candles burn and the sun moves, and updates once a frame at most ([#78](https://github.com/fresolina/unity-starter-kit/issues/78)) ([ca4fb88](https://github.com/fresolina/unity-starter-kit/commit/ca4fb88b56ecdb338074477ad8822454b2ad80a9))
* Texel Linked GI spends no texels on hidden faces, and bakes floors, ceilings and ground under a house right ([#86](https://github.com/fresolina/unity-starter-kit/issues/86)) ([74f77d4](https://github.com/fresolina/unity-starter-kit/commit/74f77d4e7acee2fc723cd3169edded0be438eae8))
* with Auto Exposure, rooms stay lit when a window or flame comes into view, dark rooms stay dark, and flames keep their colour ([#92](https://github.com/fresolina/unity-starter-kit/issues/92)) ([d84f621](https://github.com/fresolina/unity-starter-kit/commit/d84f621030278b2821875abb72ad784d1f799ff1))
