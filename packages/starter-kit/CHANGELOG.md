# Changelog

## [2.0.0](https://github.com/fresolina/unity-starter-kit/compare/1.1.0...2.0.0) (2026-12-26)


### ⚠ BREAKING CHANGES

* The starter kit is now com.acurati.starter-kit, for Unity 6.7, at packages/starter-kit

### Features

* add Texel Linked Realtime GI, bounced light from lights that move and through doors that swing ([#70](https://github.com/fresolina/unity-starter-kit/issues/70)) ([b6bacdd](https://github.com/fresolina/unity-starter-kit/commit/b6bacddd0e7cc9f84c932f131056bae01da8a2e1))
* **DynamicTextures:** Support height map for bricks ([#30](https://github.com/fresolina/unity-starter-kit/issues/30)) ([ffa074c](https://github.com/fresolina/unity-starter-kit/commit/ffa074c4daa1353b98d3c52c4f71c620ec3cb229))
* servers hold rooms with lobbies, and the network client is C# ([#85](https://github.com/fresolina/unity-starter-kit/issues/85)) ([b18319c](https://github.com/fresolina/unity-starter-kit/commit/b18319c54afa98f92b96cca6b83a145ff5b1e332))
* Set Up Project gives a project the kit's recommended settings and web page ([#77](https://github.com/fresolina/unity-starter-kit/issues/77)) ([eb24dab](https://github.com/fresolina/unity-starter-kit/commit/eb24dabdb58e0feab9e6ec0815f5ddddcf9a891d))
* the netcode and server work for any game, with a server list and player profiles ([#82](https://github.com/fresolina/unity-starter-kit/issues/82)) ([9b87abe](https://github.com/fresolina/unity-starter-kit/commit/9b87abe81269e550f8d4617cbfa7946519380b86))
* The starter kit is now com.acurati.starter-kit, for Unity 6.7, at packages/starter-kit ([6050b00](https://github.com/fresolina/unity-starter-kit/commit/6050b00845d274c78cf94467c88a1867e82252a7))
* vehicle rig, driving input and per-device input for the Player ([#72](https://github.com/fresolina/unity-starter-kit/issues/72)) ([899245f](https://github.com/fresolina/unity-starter-kit/commit/899245f7c498ac8faea611a0b08284d5303ef1e0))
* Virtual joystick controller ([#28](https://github.com/fresolina/unity-starter-kit/issues/28)) ([b172a7e](https://github.com/fresolina/unity-starter-kit/commit/b172a7e0f2de455698cd66621605faecc7d1aab9))


### Bug Fixes

* **baked-gi:** cellar door gi sun shadow ssr ([#57](https://github.com/fresolina/unity-starter-kit/issues/57)) ([13c8110](https://github.com/fresolina/unity-starter-kit/commit/13c811085ba5630761e77916716e6f6528a0c73c))
* Fix touch controls and the settings menu on phones ([#49](https://github.com/fresolina/unity-starter-kit/issues/49)) ([0f120a2](https://github.com/fresolina/unity-starter-kit/commit/0f120a29d05961989909026c293c1f4f5d16a645))
* games can have their input read ahead of physics, a frame sooner ([#91](https://github.com/fresolina/unity-starter-kit/issues/91)) ([c5e7cf9](https://github.com/fresolina/unity-starter-kit/commit/c5e7cf950a8a0e8ca9c00b1365e27b626a09d58b))
* keys set in the Inspector are the ones a component listens to ([#88](https://github.com/fresolina/unity-starter-kit/issues/88)) ([b68caa5](https://github.com/fresolina/unity-starter-kit/commit/b68caa525452a09f43a3c4f91ba1115fc1ab0675))
* phones and tablets start on the Mobile quality level in a browser ([#89](https://github.com/fresolina/unity-starter-kit/issues/89)) ([6f8946b](https://github.com/fresolina/unity-starter-kit/commit/6f8946b4911e3c7ba733df79aa9fea42b17363d7))
* Picking from the VR menu's dropdown lists no longer gets stuck ([#24](https://github.com/fresolina/unity-starter-kit/issues/24)) ([7530878](https://github.com/fresolina/unity-starter-kit/commit/75308784b3dd88f28de8f573bcfbb735fd6a29f0))
* Statics cleanup warnings ([#26](https://github.com/fresolina/unity-starter-kit/issues/26)) ([1824edf](https://github.com/fresolina/unity-starter-kit/commit/1824edfd26782790e7b58e67602a88231818603d))


### Changed

* Simplify interaction prompts ([#44](https://github.com/fresolina/unity-starter-kit/issues/44)) ([90e128e](https://github.com/fresolina/unity-starter-kit/commit/90e128e29194fbd3cd768176f504710710577d89))
* with Auto Exposure, rooms stay lit when a window or flame comes into view, dark rooms stay dark, and flames keep their colour ([#92](https://github.com/fresolina/unity-starter-kit/issues/92)) ([d84f621](https://github.com/fresolina/unity-starter-kit/commit/d84f621030278b2821875abb72ad784d1f799ff1))

## [1.1.0](https://github.com/fresolina/unity-starter-kit/compare/1.0.0...1.1.0) (2026-12-02)


### Features

* Anime shader ([#18](https://github.com/fresolina/unity-starter-kit/issues/18)) ([59d65da](https://github.com/fresolina/unity-starter-kit/commit/59d65da5078492c78cf31815666152d8289e2bab))
* Deterministic network system supporting WebTransport ([#20](https://github.com/fresolina/unity-starter-kit/issues/20)) ([b40c7b8](https://github.com/fresolina/unity-starter-kit/commit/b40c7b8cc548793b895e6bcd5dddf31e76285101))
* Dialogue system and localization ([#13](https://github.com/fresolina/unity-starter-kit/issues/13)) ([c260081](https://github.com/fresolina/unity-starter-kit/commit/c260081d1915be39dc819e4e16d807d6a593f178))
* Escape exits a dialogue ([#17](https://github.com/fresolina/unity-starter-kit/issues/17)) ([f23ed87](https://github.com/fresolina/unity-starter-kit/commit/f23ed8732f9ae0e65c2d421436a260ed5cab9303))
* HUD marks the action a left click runs with a mouse icon ([#19](https://github.com/fresolina/unity-starter-kit/issues/19)) ([f91375c](https://github.com/fresolina/unity-starter-kit/commit/f91375c3371c627d1a80c6bf3a11fb6a0f4f1745))

## 1.0.0 (2026-10-08)


### Features

* Add Flame Volume shader and prefab ([#2](https://github.com/fresolina/unity-starter-kit/issues/2)) ([e2e68c3](https://github.com/fresolina/unity-starter-kit/commit/e2e68c301826af719b35ea65c8f392abf80310d2))
* **FlameVolume:** Add blue color, and candle using it ([#4](https://github.com/fresolina/unity-starter-kit/issues/4)) ([e023930](https://github.com/fresolina/unity-starter-kit/commit/e02393017b0b51e3d334de0e47ad43a2c9517f15))
* **Grab:** Support grab anchor for position in hand ([#5](https://github.com/fresolina/unity-starter-kit/issues/5)) ([5a7b2f6](https://github.com/fresolina/unity-starter-kit/commit/5a7b2f6314799b7a9cc9240d1352e4a57f3643f7))
* Improve interaction system ([#10](https://github.com/fresolina/unity-starter-kit/issues/10)) ([8da10bb](https://github.com/fresolina/unity-starter-kit/commit/8da10bba1d2b9e370f913ef41bec77756afc287d))
* Keep the cursor hidden through cutscenes ([0f28f99](https://github.com/fresolina/unity-starter-kit/commit/0f28f99b20e2a15fd2878ec2181d8f724d695119))
* Let a Grab subclass name the Drop action ([0f28f99](https://github.com/fresolina/unity-starter-kit/commit/0f28f99b20e2a15fd2878ec2181d8f724d695119))
* player controllers, settings menu, interactions ([#1](https://github.com/fresolina/unity-starter-kit/issues/1)) ([100f8b2](https://github.com/fresolina/unity-starter-kit/commit/100f8b25a054871d22a8f17541ea779a8d3e9fcd))
* Save and load the game ([#8](https://github.com/fresolina/unity-starter-kit/issues/8)) ([36ab7f0](https://github.com/fresolina/unity-starter-kit/commit/36ab7f02ae097b9b6118a7472824e67342e070b6))


### Bug Fixes

* Show the hint instead of running a dimmed interaction ([0f28f99](https://github.com/fresolina/unity-starter-kit/commit/0f28f99b20e2a15fd2878ec2181d8f724d695119))

## Changelog

All notable changes to this package are documented here.

This file is maintained by [release-please](https://github.com/googleapis/release-please) from the
conventional commit messages on `main` — add entries by writing `feat:` / `fix:` commits rather
than by editing it directly.
