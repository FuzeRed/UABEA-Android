# UABEA-Android porting roadmap

| Part | Scope | Status |
|------|-------|--------|
| 1 | Repo scaffold, Android head project, CI APK build, SAF file picker test | done |
| 2 | `UABEA.Shared` core library; bottom-tab shell (Info / Asset Info / Textures / Import / Settings) with green status lights; Info tab opens bundles/assets files | done |
| 3 | Asset Info tab: asset list, search, action sheet (View Data, Export Raw/Dump, Remove) | done |
| 4 | Import Raw/Dump, Edit Data, Apply/Save As, Info-tab import/remove, Save bundle as | done |
| 5 | Rename bundle files, LZ4/LZMA save, type filter, batch export to folder | done |
| 5b | Add Asset, Dependencies, batch import, mod packages (emip) | next |
| 6 | TextAsset + Font plugins built in (import/export from the asset sheet) | done |
| 6b | AudioClip plugin (FSB5 -> audio) | |
| 7 | Textures tab: preview, PNG export (managed decode), PNG import for RGBA32/ARGB32/BGRA32/RGB24/Alpha8/R8/RGB565/DXT1/DXT5 | done |
| 7b | Native codecs for ETC/ASTC/PVRTC/crunch encode + crunch decode (needs Android builds of PVRTexLib/ISPC/crnlib), Switch swizzle | |
| 8 | Import tab: batch import from a folder (textures, raw, dumps, TextAsset/Font) | done |
| 9 | AudioClip export + audio replace (wav/ogg/mp3 -> PCM16 FSB5 inside the bundle) | this commit |
| 10 | Models: Mesh and GameObject export to OBJ, replace Mesh from OBJ (static meshes); decoder checked against AssetStudio (all vertex formats, compressed meshes) | this commit |
| 11 | glTF/GLB export: hierarchy, materials + textures, skinned meshes (no animations yet) | done |
| 12 | 3D viewer (software renderer: orbit/zoom, textures, skinning) + animation player (legacy and Mecanim transform clips) | this commit |
| 13 | Add Asset, Dependencies, mod packages; release signing; GLB animations; humanoid clips | |

Key constraints: Avalonia on Android is single-view (no `Window`), file access is stream-based (SAF), no dynamic plugin DLL loading, no PublishAot, native libs need Android builds.
