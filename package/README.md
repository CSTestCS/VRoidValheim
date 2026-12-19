# VRoid Valheim

Swap your Viking for any **VRoid Studio avatar** (`.vrm` file).

* The avatar **keeps its own proportions** and uses all of Valheim's animations (walking, swimming, attacking, sitting, emotes...).
* The avatar is **scaled to your Viking's height** automatically. You can fine-tune it with a slider.
* You can **link parts of the model (each texture) to equipment slots**. For example, the jacket shows only while you wear chest armor, the boots only with leg armor, and the hair hides when you put on a helmet.
* Hair, skirts and accessories **sway** (VRM spring bones). The avatar **blinks**.
* Weapons, shields and tools sit in the avatar's hands and on its back.
* Works with VRM 0.x and VRM 1.0 files from VRoid Studio. It does not need UniVRM, asset bundles, or any other mod besides BepInEx.

## Installation (no command prompt needed)

### Option A: Mod manager (r2modman / Thunderstore Mod Manager / Gale)
1. Install **BepInExPack_Valheim** from the mod manager's online list.
2. Go to *Settings → Import local mod*, choose `VRoidValheim-<version>-Thunderstore.zip`, and confirm.
3. Start the game with the mod manager's **Start modded** button.

### Option B: Manual, with BepInEx included
1. In Steam, right-click **Valheim → Manage → Browse local files**. The Valheim folder opens.
2. Open `VRoidValheim-<version>-ManualInstall.zip` and drag **everything inside it** into that Valheim folder. Allow it to merge or replace files.
3. Start Valheim from Steam as usual.

To uninstall, delete `BepInEx/plugins/VRoidValheim`. To remove modding completely, also delete `winhttp.dll`.

## Choosing your avatar
1. In VRoid Studio, use **Export → Export as VRM** to save your character as a `.vrm` file.
2. In Valheim, on the character select screen or in game, press **F8**.
3. Click **Import .vrm file...** and pick your file. The avatar shows up right away.
   (You can also copy `.vrm` files into the folder that **Open avatar folder** shows.)
4. To give each character its own avatar, select a character and pick a file. Tick *"Use my choice for all of my characters"* to use one avatar for every character.

## Linking model parts to equipment
Open **F8 → Equipment parts**. Each row is one texture of your model, with a thumbnail. Click **Find** to make that part flash on your character.

Use ◄ ► to choose a slot:

| Slot | Valheim item |
|---|---|
| Always visible | (default) |
| Helmet | helmets and hoods |
| Chest armor | chest pieces |
| Leg armor | leg pieces |
| Cape | capes |
| Belt / utility | Megingjord and other utility items |
| Trinket | trinkets |
| Weapon / tool (right hand) | anything held in the right hand |
| Shield / torch (left hand) | anything held in the left hand |
| Always hidden | never shown |

For each slot, choose whether the part is **shown when equipped** or **hidden when equipped**.

Some typical setups for a VRoid model:

* `Tops_...` → Chest armor, *show when equipped*
* `Bottoms_...` and `Shoes_...` → Leg armor, *show when equipped*
* `Hair...` → Helmet, *hide when equipped* (only useful if Valheim helmets are shown, see below)
* `Accessory...` → Cape or Trinket

Settings are saved separately for each `.vrm` file.

**Valheim armor meshes** (F8 → Display): by default Valheim's own armor is not drawn, so your VRoid outfit acts as the armor. You can also choose *Hide assigned slots* or *Show all*.

## Multiplayer
Other players need this mod and **the same `.vrm` file** (same file name) in their avatar folder to see your avatar. Everyone else sees your normal Viking. Armor stats and gameplay are unchanged.

## If something looks wrong
* **Avatar too dark, pink, or see-through:** F8 → Display → *Shader*. Try the other options. *Brightness* and *Shininess* are there too.
* **Black or jagged edges around eyelashes, eyes or hair:** F8 → Display → *Transparency*. Try *Smooth (blend)*. The line under it shows which method passed the in-game test.
* **Feet float or sink a little:** F8 → Avatar → *Raise/lower*.
* **Wrong size:** F8 → Avatar → *Height*.
* All options are also in `BepInEx/config/com.vroidvalheim.avatar.cfg`, or in your mod manager's config editor.
* Errors appear in `BepInEx/LogOutput.log`.

## Known limitations
* When you die, the ragdoll uses the normal Viking body.
* VRoid's toon shader (MToon) is replaced by a shader that ships with the game, so the avatar looks slightly less "anime" than in VRoid Studio.
* Facial expressions other than blinking are not used.
