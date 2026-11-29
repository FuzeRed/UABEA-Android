# UABEA-Android porting roadmap

| Part | Scope | Status |
|------|-------|--------|
| 1 | Repo scaffold, Android head project, CI APK build, SAF file picker test | done |
| 2 | `UABEA.Shared` core library; bottom-tab shell (Info / Asset Info / Textures / Import / Settings) with green status lights; Info tab opens bundles/assets files | done |
| 3 | Asset Info tab: asset list, search, action sheet (View Data, Export Raw/Dump, Remove) | done |
| 4 | Import Raw/Dump, Edit Data, Apply/Save As, Info-tab import/remove, Save bundle as | this commit |
| 5 | Rename, Add Asset, GoTo, Filter, Dependencies, bundle compression, mod packages | next |
| 6 | Plugins linked statically (TextAsset, Font, AudioClip) | |
| 7 | Texture plugin + native encoders (NDK build of TexToolWrap) | |
| 8 | Android polish: scoped-storage paths, touch UI, release signing | |

Key constraints: Avalonia on Android is single-view (no `Window`), file access is stream-based (SAF), no dynamic plugin DLL loading, no PublishAot, native libs need Android builds.
