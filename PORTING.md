# UABEA-Android porting roadmap

| Part | Scope | Status |
|------|-------|--------|
| 1 | Repo scaffold, Android head project, CI APK build, SAF file picker test | done |
| 2 | `UABEA.Shared` core library; bottom-tab shell (Info / Asset Info / Textures / Import / Settings) with green status lights; Info tab opens bundles/assets files | done |
| 3 | Asset Info tab: asset list, search, action sheet (View Data, Export Raw/Dump, Remove) | this commit |
| 4 | Import Raw/Dump, Edit Data, Save/Save As, Info-tab import/rename/remove | next |
| 5 | Remaining dialogs: Search, GoTo, Filter, Add Asset, Dependencies, ModMaker, LoadModPackage | |
| 6 | Plugins linked statically (TextAsset, Font, AudioClip) | |
| 7 | Texture plugin + native encoders (NDK build of TexToolWrap) | |
| 8 | Android polish: scoped-storage paths, touch UI, release signing | |

Key constraints: Avalonia on Android is single-view (no `Window`), file access is stream-based (SAF), no dynamic plugin DLL loading, no PublishAot, native libs need Android builds.
