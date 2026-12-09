# Changelog

## [0.2.0](https://github.com/greenyarik0505-jpg/windows-tools/compare/v0.1.0...v0.2.0) (2026-12-09)


### Features

* **agents:** publish live Claude Code sessions to the activity hub ([#121](https://github.com/greenyarik0505-jpg/windows-tools/issues/121)) ([725c4a8](https://github.com/greenyarik0505-jpg/windows-tools/commit/725c4a85d6d5af5010ea02dc9d1d575d05a702ed))
* **app:** add auto-updater with SHA-256 verification ([#140](https://github.com/greenyarik0505-jpg/windows-tools/issues/140)) ([c3f6306](https://github.com/greenyarik0505-jpg/windows-tools/commit/c3f63065be195f4f04638770d4c5140d39f4a49a)), closes [#46](https://github.com/greenyarik0505-jpg/windows-tools/issues/46)
* **app:** settings window with General, Modules and About pages ([#151](https://github.com/greenyarik0505-jpg/windows-tools/issues/151)) ([42fcf3f](https://github.com/greenyarik0505-jpg/windows-tools/commit/42fcf3f22904da8b734298ac5a09845c679dd95a))
* **app:** start WindowsTools with Windows from the settings window ([#149](https://github.com/greenyarik0505-jpg/windows-tools/issues/149)) ([5198fc4](https://github.com/greenyarik0505-jpg/windows-tools/commit/5198fc4f5aae431a9e8d07b0c90b38a3d44f05e5))
* **core:** add TryUpdate so late updates cannot resurrect removed activities ([#147](https://github.com/greenyarik0505-jpg/windows-tools/issues/147)) ([ed83b31](https://github.com/greenyarik0505-jpg/windows-tools/commit/ed83b313c961e58d2587bcdc2bc4e96095947416))
* **core:** version settings and migrate older files ([#146](https://github.com/greenyarik0505-jpg/windows-tools/issues/146)) ([6ad1063](https://github.com/greenyarik0505-jpg/windows-tools/commit/6ad1063a5ccd3adb3d6f6d0dffc92406995d6a08))
* **island:** add live media playback controls ([#142](https://github.com/greenyarik0505-jpg/windows-tools/issues/142)) ([aaadd56](https://github.com/greenyarik0505-jpg/windows-tools/commit/aaadd56aa2623d22bfbada262d1eddf5393fea7a)), closes [#34](https://github.com/greenyarik0505-jpg/windows-tools/issues/34)
* **island:** add timers, stopwatch, and focus sessions ([#144](https://github.com/greenyarik0505-jpg/windows-tools/issues/144)) ([cd6d04d](https://github.com/greenyarik0505-jpg/windows-tools/commit/cd6d04ddff5ff45e1f294a68fe953f83feebb7a1)), closes [#35](https://github.com/greenyarik0505-jpg/windows-tools/issues/35)
* **monitor:** add power and battery status module ([#143](https://github.com/greenyarik0505-jpg/windows-tools/issues/143)) ([9cadfcc](https://github.com/greenyarik0505-jpg/windows-tools/commit/9cadfccb324e4d40ed853c969864b96376aeb0e0)), closes [#57](https://github.com/greenyarik0505-jpg/windows-tools/issues/57)


### Bug Fixes

* **app:** update all windows and modules immediately on language change ([#145](https://github.com/greenyarik0505-jpg/windows-tools/issues/145)) ([fb84a03](https://github.com/greenyarik0505-jpg/windows-tools/commit/fb84a035d9bd6058c1079af59c1a89a91c59401d))
* **island:** keep the Island overlay topmost ([#139](https://github.com/greenyarik0505-jpg/windows-tools/issues/139)) ([8d7b113](https://github.com/greenyarik0505-jpg/windows-tools/commit/8d7b113ae556d9c0b236e892cb9b6b1390324800))

## 0.1.0 (2026-12-04)


### Features

* **app:** add light, dark, and system theme support ([#128](https://github.com/greenyarik0505-jpg/windows-tools/issues/128)) ([00e585e](https://github.com/greenyarik0505-jpg/windows-tools/commit/00e585e2504fd6aa45a8a7f9bac4049701e09a5d))
* **app:** add tray icon, context menu and flyout ([#110](https://github.com/greenyarik0505-jpg/windows-tools/issues/110)) ([c290a6d](https://github.com/greenyarik0505-jpg/windows-tools/commit/c290a6de8ff30ed227c4ae5da56141ac363d65ca))
* **core:** add IActivityHub contract and overlay interop ([#116](https://github.com/greenyarik0505-jpg/windows-tools/issues/116)) ([d354b2d](https://github.com/greenyarik0505-jpg/windows-tools/commit/d354b2d6a8f756aa3e1d45f1a7b88c0da3e19dcf))
* **core:** add IModule contract, ModuleManager, DI and logging ([#107](https://github.com/greenyarik0505-jpg/windows-tools/issues/107)) ([3b2178a](https://github.com/greenyarik0505-jpg/windows-tools/commit/3b2178ae3fc722902f787cda391b86fbda22c6dd))
* **core:** add localization service and uk-UA/en-US resources ([#127](https://github.com/greenyarik0505-jpg/windows-tools/issues/127)) ([e4aa7ee](https://github.com/greenyarik0505-jpg/windows-tools/commit/e4aa7eeea98c36422c05dee9c3d1ab096835a0fc)), closes [#12](https://github.com/greenyarik0505-jpg/windows-tools/issues/12)
* **interop:** add CsWin32 safe handle patterns ([#114](https://github.com/greenyarik0505-jpg/windows-tools/issues/114)) ([758664f](https://github.com/greenyarik0505-jpg/windows-tools/commit/758664f1b0b1ca8b85d9e4aa2862467c46612c5d))
* **island:** add Island overlay module ([#117](https://github.com/greenyarik0505-jpg/windows-tools/issues/117)) ([dc66251](https://github.com/greenyarik0505-jpg/windows-tools/commit/dc662510384e3bf50e6e8162679c1a886f36f02a))
* **tools:** add reference Tools module with keep-awake ([#129](https://github.com/greenyarik0505-jpg/windows-tools/issues/129)) ([22cd89f](https://github.com/greenyarik0505-jpg/windows-tools/commit/22cd89fec644a6e00837e371e4716e0931ba5054))


### Bug Fixes

* **app:** fix unpackaged startup crashes in ThemeService and TrayFlyoutWindow ([#130](https://github.com/greenyarik0505-jpg/windows-tools/issues/130)) ([55af513](https://github.com/greenyarik0505-jpg/windows-tools/commit/55af51382c92d58102b9a0f18a488c14aafba2ff))
