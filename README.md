# VRoid Valheim

A BepInEx mod for Valheim (Steam, Unity 6 builds from patch 0.221.10 onward). It replaces your Viking with a VRoid Studio avatar (`.vrm`).

**Download the finished mod from [`dist/`](dist/):**

| File | Use it if... |
|---|---|
| `VRoidValheim-1.2.0-ManualInstall.zip` | you don't use a mod manager. Drag its contents into your Valheim folder. BepInEx is included. |
| `VRoidValheim-1.2.0-Thunderstore.zip` | you use r2modman / Thunderstore Mod Manager / Gale (*Import local mod*). |

[package/README.md](package/README.md) explains how to install and play.

## Source layout
* `src/`: the plugin (C#, netstandard2.1). It includes its own VRM 0.x/1.0 loader, so it doesn't depend on UniVRM.
  It reaches the game's classes through reflection, so it compiles without Valheim's DLLs.
* `package/`: Thunderstore manifest, icon and README.
* `tools/package.sh`: build script for developers (needs the .NET SDK). Players never need it.
