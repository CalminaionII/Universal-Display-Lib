# Universal Display Lib - guide for modders

This guide shows you how to make your own display blocks with Universal Display Lib: shelves, cabinets, windows, drawers, stands - anything players can put items on, open and shut.

**You do not need to write any C#.** Everything here is JSON files plus a model made in Vintage Story Model Creator. The ModDB page only has room for the short version; this is the full one. Questions and bug reports: the Universal Display Lib page on mods.vintagestory.at.

New to the lib? Read **Words used in this guide**, then follow **Quick Start** from top to bottom. Everything after that is for when you want more.

## Contents

1. [Words used in this guide](#words-used-in-this-guide)
2. [Where your files go](#where-your-files-go)
3. [Quick Start - your first display block](#quick-start---your-first-display-block)
4. [Display surfaces](#display-surfaces)
5. [Parts that open (panes)](#parts-that-open-panes)
6. [Boxes come from your model](#boxes-come-from-your-model)
7. [Drawers - surfaces that move](#drawers---surfaces-that-move)
8. [Making items sit right](#making-items-sit-right)
9. [Materials - one block in every wood](#materials---one-block-in-every-wood)
10. [Block attribute reference](#block-attribute-reference)
11. [Levitating displays](#levitating-displays)
12. [For C# mods](#for-c-mods)
13. [Shipping your mod](#shipping-your-mod)
14. [Common mistakes](#common-mistakes)

---

## Words used in this guide

| Word | What it means |
|---|---|
| **Blocktype** | The JSON file that defines a block (`assets/yourmod/blocktypes/...`). |
| **Shape** | Your model, exported from Model Creator as JSON (`assets/yourmod/shapes/...`). |
| **Element** | One cube in your shape. Elements can have children inside them. |
| **Voxel** | 1/16 of a block. A full block is 16 × 16 × 16 voxels. Model Creator measures in voxels. |
| **Surface** | A place on your block where players can put items. You mark it with a specially named element. |
| **Pane** | **Any part of your block that opens and shuts** - a window leaf, a door, a drawer, a lid, a shutter. The lib calls them all panes. Panes are numbered from 0. |
| **Display category** | A name for "how items sit on this surface" (for example `shelf` or `box`). Items can have different display settings for each category. |
| **Domain** | The `yourmod:` part in front of a path. `game:` is vanilla. Without a domain, most paths mean your own mod. |
| **Lang key** | A name for a piece of text, translated in `assets/yourmod/lang/en.json`. |
| **Patch** | A JSON file in `assets/yourmod/patches/` that changes someone else's file (vanilla or another mod) without copying it. |
| **ByType** | Any setting can have a `...ByType` version that gives each block variant its own value, for example `transformByType`. The first key that matches wins, so put a `*` key last. |

---

## Where your files go

A content mod that adds one display block looks like this:

```
yourmod/
├── modinfo.json
└── assets/
    └── yourmod/
        ├── blocktypes/displaybox.json        <- the block
        ├── shapes/block/displaybox.json      <- the model from Model Creator
        ├── textures/block/...                <- your textures
        ├── lang/en.json                      <- block names and other text
        ├── recipes/grid/displaybox.json      <- optional: crafting recipe
        ├── patches/...                       <- optional: display data for other mods' items
        └── config/universaldisplay/materials/
            └── wood.json                     <- optional: see Materials
```

Replace `yourmod` everywhere with your own mod id (lowercase, no spaces).

---

## Quick Start - your first display block

This makes a simple box that players can put items on. Nothing on it opens.

### Step 1 - Add the lib as a dependency

Your block uses the lib's block classes, so your mod needs the lib installed. In `modinfo.json`, add `universaldisplaylib` to your `dependencies` (keep the `game` entry you already have):

```json
"dependencies": {
  "universaldisplaylib": "1.6.0"
}
```

Use the version of the lib you are building and testing with. The number is the **lowest** version your mod will accept, so if you use a feature marked "1.6.0 and later" in this guide, the number must be at least `1.6.0`.

### Step 2 - Make your model and mark the surface

In Model Creator, build your box as normal. Then add **one extra cube** where items should stand, and name it:

```
psurface0-w16-h4-d16-box
```

- The **bottom** of this cube is where items rest. Put it where the floor of your box is.
- The name holds all the settings. `psurface0` = surface number 0, `w16 h4 d16` = 16 wide, 4 high, 16 deep (in voxels), `box` = display category. All explained in [Display surfaces](#display-surfaces).

Export the shape to `assets/yourmod/shapes/block/displaybox.json`.

> **Important - check your textures after every export.** Model Creator saves `"textures": {}` (empty) when it re-exports a shape. Open the exported file and put your textures back, or your block will draw blank.

### Step 3 - Write the blocktype

Create `assets/yourmod/blocktypes/displaybox.json`:

```json
{
  "code": "displaybox",
  "class": "BlockUniversalDisplay",
  "entityClass": "BEUniversalDisplay",
  "shape": {
    "base": "yourmod:block/displaybox",
    "ignoreElements": [ "psurface0-w16-h4-d16-box" ]
  },
  "behaviors": [
    { "name": "DisplaySurfaces" }
  ],
  "attributes": {
    "canOpen": false
  },
  "creativeinventory": { "general": [ "*" ] },
  "drawtype": "JSON",
  "lightAbsorption": 0,
  "sideopaque": { "all": false },
  "sidesolid": { "all": false }
}
```

What each part does:

| Line | Why it is there |
|---|---|
| `class` / `entityClass` | The lib's own block and block entity. They place the block, hold the items, play animations and save everything. **Always use both together.** |
| `ignoreElements` | Hides the surface cube so it is not drawn in the game. **Every** `psurface` cube must be listed here. The lib still reads it. |
| `DisplaySurfaces` | Turns your `psurface` cubes into places items can go. |
| `canOpen: false` | Nothing on this block opens. It defaults to `true`, so set it on blocks with no panes. |

You do **not** need selection or collision boxes. The lib measures them from your model (see [Boxes come from your model](#boxes-come-from-your-model)).

### Step 4 - Give it a name

In `assets/yourmod/lang/en.json`:

```json
{
  "block-displaybox": "Display Box"
}
```

### Step 5 - Test it

Load a world, find your block in the creative inventory, place it and put an item on it.

If a surface name is wrong, the log says which element and what it expected:
`[UniversalDisplayLib] ... looks like a psurface but ...`

**Done!** Most of the game's items already work on your block - see [Display surfaces](#display-surfaces) for why.

---

## Display surfaces

A surface is one cube in your shape. Its **name** is its whole setup:

```json
{ "name": "psurface0-w16-h4-d16-box", "from": [ 0, 10, 0 ], "to": [ 16, 14, 16 ] }
```

| Part of the name | Meaning |
|---|---|
| `psurface0` | The surface's number, starting at 0. A block can have several (an inner sill, an outer sill, a shelf), each used on its own. Other settings refer to surfaces by this number. |
| `w16` `h4` `d16` | Width, headroom and depth for items, in voxels. Headroom limits how high items can stack. |
| `box` | The display category - **any name you like**. Optional: leave it off (`psurface0-w16-h4-d16`) and it is `shelf`, vanilla's own. |

Rules:

- Items stand on the cube's floor (its `from` height). Draw the cube where items should rest.
- Items sit on a half-voxel grid, centred where the player clicks, and must fit wholly inside the surface.

### What the display category does

The category decides **which display settings an item uses** on this surface. A surface ending `-box` reads the item's `displayable.box` settings. So the same item can sit one way on your block and another way on a window or a vanilla shelf, without any of them overwriting each other.

**Items nobody has set up still work.** If an item has no settings for your category, the lib falls back in this order:

1. `displayable.<your category>` (for example `displayable.box`)
2. `displayable.shelf` (vanilla's shelf settings)
3. `shelvable`
4. a plant's potted form

So most of the game's items can go on your block before you write a single patch.

> **Keep your category name the same everywhere.** If your surface is `...-box`, your item patches must use `displayable.box`. A patch for a different category does nothing on your block.

**Which category should I pick?**
- **Leave it off** (`shelf`) if items should look exactly as they do on vanilla shelves.
- **Use your own name** (like `box`) if you want to adjust how items sit on your block only.

---

## Parts that open (panes)

A pane is any part that opens: a door, a window leaf, a drawer, a lid. To add one:

**1. Animate it in Model Creator.** Make one animation that opens the part and one that shuts it. Note each animation's **code** (not its display name - they can be different).

**2. List the moving elements** in `animatedElements`. Only these are animated each frame. The rest of the block is drawn with the terrain, which keeps it fast.

**3. Add one entry to `frameBoxGroups` per pane**, pane 0 first, naming its two animations.

**4. Set `canOpen` to `true`** (or remove it - `true` is the default).

```json
"attributes": {
  "canOpen": true,
  "animatedElements": [ "Door" ],
  "frameBoxGroups": [
    { "animOpen": "open", "animClose": "close" }
  ]
}
```

> If you misspell an animation code, nothing errors - the pane just never moves. Check the codes first if a pane does not open.

### Windows vs drawers - `sealsRoom`

By default a pane **seals the room** when shut, like a window. Opening it lets air through, which the game's room check needs to know about. For that, the block needs two variants, `closed` and `open`:

```json
"variantgroups": [ { "code": "state", "states": [ "closed", "open" ] } ]
```

Opening the pane swaps the block to `open`, so the room check sees the gap and the open sides stop being solid.

A drawer, an interior door or a shutter over a solid wall is **not** a gap in the wall. Give those panes `"sealsRoom": false`. They then never swap the block, so they need no variants. They also use the `toggleSolid` sound.

### Every pane option

Each entry in `frameBoxGroups`:

| Option | What it does | Default |
|---|---|---|
| `animOpen` / `animClose` | **Required.** The animation **codes** that open and shut this pane. | - |
| `sealsRoom` | Whether the shut pane seals the room (see above). | `true` |
| `openLabel` / `closeLabel` | What the interaction help says a click does - a lang key or plain text, such as `"Pull out"` / `"Push in"`. (1.2.2+) | "Open" / "Close" |
| `openSound` / `closeSound` | This pane's own sounds instead of the block's `displaySounds`. (1.2.2+) | block's sounds |
| `animSpeed` | Speed, multiplied by the player's animation speed setting - `0.5` for a heavy door, `2` for a drawer. (1.2.2+) | `1` |
| `autoCloseSeconds` | The pane shuts itself this many seconds after opening. It waits if something open is in its way. (1.2.2+) | `0` (never) |
| `openState` / `closedState` | The block info's words for this pane's state. (1.2.2+) | "Open" / "Closed" |
| `boxStaysShut` | `true`: the pane keeps its shut box while open, so it swings out with nothing to bump into or click. Room to open is still checked along the real swing. Good for awnings and hoppers. | `false` |
| `windBlown` | `true` or `false`: whether this pane rocks in the wind. Left out, the lib decides: a pane that seals the room and swings more than 2 voxels out of the wall counts; a sash, a slider or a `sealsRoom: false` pane does not. (1.5.0+) | automatic |
| `outlineParts` | Element names: only these parts of the pane get an outline and can be clicked - a drawer's front instead of the whole drawer. Each name is its own box (that element and everything inside it). The rest of the pane stays solid. (1.6.0+) | whole pane |
| `needsOpen` | Another pane's number: this pane only works while that one is open - a lid on a drawer. While that pane is shut, this one has no outline and no click, and shutting that pane shuts this one first. (1.6.0+) | - |
| `coversSurfaces` | Surface numbers this pane blocks while shut - a lid: nothing goes in or out until it is open. (1.6.0+) | - |
| `isWindow` | Old name for `sealsRoom`. Still read; use `sealsRoom` in new blocks. | - |

### When a pane has no room to open - `UDAutoBoxes`

Before a pane opens, the lib checks its whole swing. If something is in the way, the pane stays shut and the player is told why.

If you would rather it open part-way, make a smaller animation in your shape and add the `UDAutoBoxes` behaviour:

```json
{ "name": "UDAutoBoxes", "properties": {
    "panes": [ { "pane": 0, "fallback": { "animOpen": "open90", "animClose": "close90" } } ] } }
```

**`pane` is required** - an entry without it is ignored.

---

## Boxes come from your model

You never write box sizes. When the world loads, the lib measures your shape:

| Part of your model | What the player gets |
|---|---|
| **A pane** | Everything a pane's `animOpen` moves is that pane: one outlined, solid box that moves with it. Clicking it opens or shuts the pane. |
| **A `Static` group** | Name an element `Static...` (any case - `Static1`, `StaticGlass`) and everything inside it gets one outlined, solid box. Use it for fixed parts you want players to aim at, like fixed glass. Clicking opens nothing; the wrench and breaking work. A Static group inside a pane belongs to the pane. |
| **Everything else** | Solid and blocks aim, with no outline - so players never aim through a frame at what is behind it. (1.2.2+; before that, solid only.) |
| **Bigger than one block** | A model taller than one block is placed as one block with invisible fillers above it. Placing needs room for all of it; breaking any part breaks all of it. A pane whose animation leaves the block gets a filler where it goes while open. Two blocks can share one space (like two shutters folding into the same gap) as long as their parts do not overlap. (1.2.0+) |
| **Room to open** | Before a pane opens, its whole swing is checked. Before it shuts, it checks it is not shutting through something else that is open. |

> A block with no pane, no Static group and no surface has **nothing outlined**. Add a `Static` group so players can see what they are aiming at.

Written boxes (`openFrameBox`, `closedFrameBox`, `staticFrameBoxes`, `collisionBoxGroups`) are only used where nothing can be measured, such as an empty model.

---

## Drawers - surfaces that move

*(1.6.0 and later)*

A surface can sit **inside a part a pane moves**. Put the `psurface` cube inside the drawer's element in your shape, and the drawer carries its items as it slides:

```json
{ "name": "Drawer", "from": [ 0.5, 1.5, 0 ], "to": [ 15.5, 2, 12 ], "children": [
  { "name": "DrawerFront", "from": [ -0.5, 0, 12 ], "to": [ 15.5, 6, 12.5 ] },
  { "name": "psurface0-w14-h5-d12-box", "from": [ 0.5, 0.5, 0 ], "to": [ 14.5, 5.5, 12 ] }
] }
```

And the pane for it:

```json
"animatedElements": [ "Drawer" ],
"frameBoxGroups": [
  {
    "animOpen": "pullout", "animClose": "pushin",
    "sealsRoom": false,
    "outlineParts": [ "DrawerFront" ],
    "openLabel": "Pull out", "closeLabel": "Push in"
  }
]
```

- The pane whose `animOpen` moves that element is the drawer. Its items move with it frame for frame, in the same light.
- Items can be placed and taken **only while the drawer is open**.
- List the nested surface in `ignoreElements` like any other.
- **A lid:** add a second pane with `needsOpen` set to the drawer's pane number and `coversSurfaces` set to the drawer's surface number.
- Wooden Display Shelves' "Wooden Display Stand with Drawers" is a complete working example.

---

## Making items sit right

**Most items need nothing.** Any item with vanilla shelf settings already works, at its own size and stacking. You only need to add settings for an item that has none, or one that is too big to fit.

The lib measures every item from its model, so you only say how it should **look** - the lib works out how much space it takes.

### The easy way - the in-game editor

1. Type `.udedit` and point at an item on any surface.
2. Move, turn and scale it - every change shows live.
3. The finished entry is written to `ModConfig/universaldisplaylib/display-entries.txt`, ready to paste.

The **Display Editor Surface** in the creative inventory is a plain slab to tune on before your block is finished. It uses its own category, `editorsurface` - change that key to your category before pasting. To tune for vanilla shelves, tune here and paste the entry under `shelf`.

### Where to put the settings

**Your own item:** add it straight into your item's file, under `attributes`:

```json
"attributes": {
  "displayable": {
    "box": {
      "behavior": "Stacking",
      "transform": { "scale": 0.8, "origin": { "x": 0.5, "y": 0, "z": 0.5 } }
    }
  }
}
```

**A vanilla or other mod's item:** use a patch in `assets/yourmod/patches/`. For a vanilla item, the file starts with `game:`. For another mod's item, add `dependsOn` so the patch is skipped when that mod isn't installed:

```json
[
  {
    "op": "addmerge",
    "path": "/attributes",
    "file": "othermod:itemtypes/lantern.json",
    "dependsOn": [ { "modid": "othermod" } ],
    "value": {
      "displayable": {
        "box": {
          "behavior": "Stacking",
          "randYRotAngle": 0,
          "particleOffset": { "x": 0, "y": 0, "z": 0 },
          "transform": {
            "translation": { "x": 0, "y": 0, "z": 0 },
            "rotation": { "x": 0, "y": 0, "z": 0 },
            "origin": { "x": 0.5, "y": 0, "z": 0.5 },
            "scale": 1
          }
        }
      }
    }
  }
]
```

> **Use `addmerge`, not `add`.** `add` replaces the item's **whole** `displayable`, including vanilla's shelf settings, which vanilla shelves need. `addmerge` adds what is missing and keeps what is there.

The `box` key must match your surface's category (see [Display surfaces](#display-surfaces)).

### The settings

| Setting | What it does |
|---|---|
| `transform` | How the item sits: translation, rotation, origin and scale, as in any of the game's transforms. An item must fit inside the surface, so scale a big one down. |
| `behavior` | `"Stacking"` lets items pile on top of each other. Left out, the item does not stack. |
| `randYRotAngle` | The spread of the small random turn, in degrees. Default 30 (up to 15 either way). `0` sits square. |
| `particleOffset` | Turns on the item's flame or smoke while displayed, at this spot - in voxels, measured on the unrotated, unscaled model. The lib turns and scales it with the item. Nothing emits without it. |
| `shape` | A different model on display, such as folded clothing. |
| `outline` | `"size"` uses a written `size` instead of the measured one: `"outline": "size", "size": { "width": 3, "height": 5, "length": 3 }`. For crossed-plane plants, whose model fills the whole block. Without `"outline": "size"`, a written size is ignored. |

Good to know:

- Your entry **replaces** vanilla's for that category completely, so include `"behavior": "Stacking"` again if you want stacking.
- Light comes from the item itself: a lantern lights the room at its own brightness, with nothing to set.
- Full lookup order: your category (code, then `displayable.<category>`), then `shelf` (code, then `displayable.shelf`), then `shelvable`, then the `universaldisplayable` flag.

---

## Materials - one block in every wood

*(1.2.0 and later. Recipes by material, the creative and handbook settings, and one handbook page per block need 1.2.3. Attribute Rendering Library is no longer needed; blocks made with it keep their materials.)*

Without materials, a shelf in 20 woods means 20 blocks (or a variant group with 20 entries). With materials, you make **one block**, and the wood is stored on each block and item like a label. The lib draws the right textures and crafts the right one from the planks used.

### How it fits together

There are four parts. Each is explained step by step below.

| Part | Where | What it says |
|---|---|---|
| **1. The materials list** | `config/universaldisplay/materials/wood.json` | "These are the woods, here are their textures and planks." |
| **2. Texture codes in your shape** | your shape file | Names for the textures that change, like `frame`. |
| **3. `UDMaterials` on the block** | your blocktype | "Texture `frame` in my shape uses the wood's `planks` texture." |
| **4. A recipe** | `recipes/grid/` | "Whatever planks the player uses, that is the wood." |

### Do I need my own materials list?

**Yes - ship your own.** The lib itself has **no** materials lists. It only reads the ones mods provide.

Every installed mod's lists go into one shared pool. When your block needs a material, the lib looks:

1. in **your own mod's** list first, then
2. in **the shared pool** (Window Display's lists first, then other mods').

So without a list of your own, your blocks only get materials if another installed mod (such as Window Display) happens to have a list of that kind. If your mod **depends** on that mod, you can rely on its list. Otherwise, a player who doesn't have it gets blocks with no materials.

Your own list also lets you:
- choose your own order in the creative tab, and
- use different textures or names for a material (your version is used for your blocks only; other mods keep theirs, and the log notes the difference).

### Step 1 - The materials list

Create `assets/yourmod/config/universaldisplay/materials/wood.json`. **The file name is the kind** - `wood.json` makes the kind `wood`. You can have `glass.json`, `metal.json` or any name you like.

The file is a list. The easiest way is one `*` entry that works for every wood, then a list of the woods to show:

```json
[
  {
    "code": "*",
    "name": "game:material-{code}",
    "item": "game:plank-{code}",
    "textures": {
      "planks": "game:block/wood/planks/{code}1",
      "debarked": "game:block/wood/debarked/{code}"
    }
  },
  { "code": "oak" },
  { "code": "birch" },
  { "code": "pine" }
]
```

How to read this:

- The `*` entry is a **template**. `{code}` is replaced with the wood's code, so for `oak`:
  - name → `game:material-oak` ("Oak")
  - item → `game:plank-oak`
  - planks texture → `game:block/wood/planks/oak1`
- `{ "code": "oak" }` just **lists** oak. It takes everything else from the `*` entry.
- Listed woods appear in the creative tab, in this order.
- Woods you don't list **still work** through `*` (any plank matching `game:plank-...` can craft it) - they just don't get their own creative tab entry.

If one wood is different, write out what is different and the rest still comes from `*`:

```json
{ "code": "veryaged",
  "textures": { "planks": "game:block/wood/planks/aged/veryaged1" },
  "overlays": { "glass": [ "game:block/overlay/dust-sparse" ] } }
```

Every setting a material can have:

| Setting | What it does |
|---|---|
| `code` | The material's id, saved on every block and item. **Never rename it after release** - existing blocks would lose their material. `*` = the template for every code not listed. |
| `name` | Lang key for its name, such as `game:material-{code}` ("Oak"). |
| `item` | The crafting ingredient that means this material - a plank, a pane, an ingot. |
| `textures` | Its textures, each with a **role** name you choose (`planks`, `debarked`, `pane` ...). Your block picks which role goes where (Step 3). |
| `overlays` | Optional. Overlays this material adds to one of your shape's textures, whatever fills it - very aged wood adds dust to the glass. |
| `source` | Optional (1.2.2+). Which mod the material belongs to, when its `item` is in another domain - Pewter's metal is `game:` but belongs to Pewter. Used for the "modded" creative and handbook choices. |
| `listedOnly` | Optional, on `*` only (1.2.2+). `true`: the `*` pattern only answers for codes that are listed. For a pattern that also matches items that are not materials. |

### Step 2 - Name the changing textures in your shape

In your shape file, the textures that should change with the material each need their own texture code. For example, a frame and a pane of glass:

```json
"textures": {
  "frame": "game:block/wood/planks/oak1",
  "glass": "game:block/glass/plain",
  "handle": "game:block/metal/ingot/brass"
}
```

The paths here are just the **defaults** - shown in Model Creator and used if no material is set. The lib replaces them.

> Remember: Model Creator empties `"textures"` on re-export. Put these back every time.

### Step 3 - Add `UDMaterials` to your block

`UDMaterials` goes in **two** places: `behaviors` **and** `entityBehaviors`. Both are needed.

```json
"behaviors": [
  { "name": "DisplaySurfaces" },
  { "name": "UDMaterials", "properties": {
      "slots": {
        "wood":  { "frame": "planks" },
        "glass": { "glass": "pane" }
      },
      "fixed": { "handle": "game:block/metal/ingot/brass" },
      "describe": [ "wood", "glass" ]
  } }
],
"entityBehaviors": [ { "name": "UDMaterials" } ]
```

`slots` is the important part. Read it as:

```
"wood":  { "frame": "planks" }
  ↑          ↑         ↑
  kind    texture    role in
 (file)   code in    the
          shape      material
```

"The shape texture `frame` gets the `planks` texture of whichever **wood** this block is made of."

You can fill several textures from one kind - `"wood": { "frame": "planks", "trim": "debarked" }`.

Every `UDMaterials` setting on a block:

| Setting | What it does |
|---|---|
| `slots` | Which shape texture each kind fills, and with which role (see above). |
| `fixed` | Shape textures that never change: `{ "handle": "game:block/metal/ingot/brass" }`. |
| `overlays` | Overlays this block always adds to a shape texture, whatever the material: `{ "frame": [ "game:block/overlay/..." ] }`. |
| `describe` | The kinds named in the item's tooltip, in order. `[ "wood", "glass" ]` shows "Oak & Plain glass". Left out: every kind in `slots`. |
| `creative` | What the creative tab shows (1.2.2+). See the table below. |
| `handbook` | The same choices for the handbook. Left out: the same as `creative`. |
| `showMaterials` | Per kind, exactly which materials show - codes, `"vanilla"` or a mod id: `{ "wood": [ "vanilla", "vanillavarnished", "sandalwood" ] }`. Combined with the `vanilla` choice. |
| `compactHandbook` | `true`: one handbook page for the block, its icon flipping through the materials. Pressing H on a stack still opens it showing that stack. |
| `handbookMods` | `true`: the handbook page says which installed mods' materials it can be made with ("Can be made with: Vanilla, Vanilla Varnished"). A block only made by stacking other material blocks (tall windows) gets no line. |

**`creative` choices** - `{ "vanilla": "all", "modded": "one" }`:

| | `vanilla` (the game's materials) | `modded` (other mods' materials) |
|---|---|---|
| `all` | every combination **(default)** | every combination |
| `each` | each material once | each material once |
| `one` | - | one stack per mod |
| `written` | only the stacks you wrote yourself | - |
| `none` | - | none **(default)** |

A plain word (`"creative": "each"`) sets `vanilla` only. What is shown never changes crafting: a recipe takes every material, shown or not.

### Step 4 - The creative inventory stack

The material is stored in a `types` tree on the block and its item:

```json
"attributes": { "types": { "wood": "oak", "glass": "plain" } }
```

Give the creative tab **one** stack like this - the lib builds every other material from it, following your `creative` setting:

```json
"creativeinventoryStacks": [ {
  "tabs": [ "general" ],
  "stacks": [ { "type": "block", "code": "displaybox",
                "attributes": { "types": { "wood": "oak", "glass": "plain" } } } ]
} ]
```

Use this **instead of** `creativeinventory`. For a block with variants, use `creativeInventoryStacksByType` and give only one variant (usually `*-closed`) a stack.

### Step 5 - One recipe for every material

*(1.2.2 and later)*

Write the recipe with an **unnamed** wildcard, and tell the lib which letter is which kind:

```json
{
  "ingredientPattern": "CBD,BAB,BBB", "width": 3, "height": 3,
  "ingredients": {
    "A": { "type": "item", "code": "windowdisplay:glasspane" },
    "B": { "type": "item", "code": "*:plank-*" },
    "C": { "type": "item", "code": "game:metalnailsandstrips-*" },
    "D": { "type": "item", "code": "game:resin" }
  },
  "copyAttributesFrom": "A",
  "attributes": { "udMaterials": { "B": "wood" } },
  "output": { "type": "block", "code": "yourmod:displaybox" }
}
```

- `"udMaterials": { "B": "wood" }` = "the items in slot B decide the **wood**".
- `*:plank-*` takes **every mod's** planks in **one** recipe. The lib only lets it craft when all the B planks are the **same** wood, and writes that wood onto the result.
- Different letters can be different kinds - a frame wood and a shelf wood.
- `copyAttributesFrom` copies another ingredient's materials - here, the glass of the pane.

> **Don't add `"name": "wood"` to the wildcard.** The game would then make a separate recipe for every plank in the game.

### Step 6 - Tooltip text (optional)

The tooltip joins each kind's material name. To shape the wording, add lang keys in your `lang/en.json`:

```json
{
  "materialkind-glass": "{0} glass",
  "material-join": " & "
}
```

For the handbook's "Can be made with" line, the lang keys are `handbook-mods-title`, `handbook-source-game` and `materialkind-name-<kind>`.

### Adding a wood from another mod

A new material is **one patch** - no recipe or blocktype changes. Use `addeach` onto a materials list, with `dependsOn` the mod the wood comes from, so the patch is skipped when that mod is missing:

```json
[
  {
    "op": "addeach",
    "path": "/-",
    "file": "yourmod:config/universaldisplay/materials/wood.json",
    "dependsOn": [ { "modid": "yourwoodmod" } ],
    "value": [
      { "code": "redcedar",
        "name": "yourwoodmod:material-redcedar",
        "item": "yourwoodmod:plank-redcedar",
        "textures": {
          "planks": "yourwoodmod:block/wood/planks/redcedar1",
          "debarked": "yourwoodmod:block/wood/debarked/redcedar" } }
    ]
  }
]
```

Your recipe's `*:plank-*` already takes its planks. Window Display adds Biodiversity, Vanilla Varnished and Wildcraft Trees woods this way.

Patching **Window Display's** list (`windowdisplay:config/universaldisplay/materials/wood.json`) instead of your own adds the wood to the shared pool, so every mod's blocks that use it get the wood - but only when Window Display is installed.

### Items with materials

*(1.2.2 and later)*

The same `UDMaterials` behaviour on an **item** makes one item that comes in every material, drawn in it in the hand, on shelves and in ground piles. Window Display's glass pane is one: `"slots": { "glass": { "glass": "pane" } }`, with `"name"` a lang key where `{0}` is the material's name, plus `creative` / `compactHandbook` as on blocks.

### Handbook pages grouped by material

Any block or item, with or without materials, can group its handbook pages:

```json
"attributes": {
  "handbookGroup": { "by": "types/wood", "title": "yourmod:chair-group", "names": "game:material-{0}" }
}
```

This gives one page per wood. `by` is the stack attribute that picks the page (left out: one page for all), `title` is a lang key with `{0}`, and `names` turns a value into its name.

---

## Block attribute reference

Everything not listed here is an ordinary block setting and works as on any block. To change one of Window Display's blocks, patch its blocktype like any file.

### The basics

| Setting | What it does |
|---|---|
| `class` | **Required.** `BlockUniversalDisplay` - places, swaps and drops the block. |
| `entityClass` | **Required.** `BEUniversalDisplay` - holds items, plays animations, works out boxes, saves everything. Always use with `class`. |
| `shape` | Your model, with every `psurface` cube listed in `ignoreElements`. |
| `canOpen` | `false` if nothing on the block opens. Default `true`. |
| `animatedElements` | The shape elements your animations move. |
| `frameBoxGroups` | One entry per pane. See [Every pane option](#every-pane-option). |
| `variantgroups` | Only for a pane that seals the room: a `state` group of `closed` / `open`. See [Windows vs drawers](#windows-vs-drawers---sealsroom). |

### Behaviours

| Behaviour | What it does |
|---|---|
| `DisplaySurfaces` | Turns `psurface` cubes into places for items. Leave it out for a block with no surfaces (like a shutter). Properties `maxXDivisions` / `maxZDivisions` (32 by default) cap how finely a surface is divided - rarely needed. |
| `UDAutoBoxes` | A smaller fallback swing for a pane that might not have room. See [When a pane has no room to open](#when-a-pane-has-no-room-to-open---udautoboxes). |
| `UDMaterials` | One block in every material. See [Materials](#materials---one-block-in-every-wood). Needs the entity behaviour of the same name too. |

### Sounds

`displaySounds` sets sounds for the whole block. A path without a domain is your own mod's. Each player's own volume setting applies.

```json
"displaySounds": {
  "toggle": "game:sounds/effect/swoosh",
  "toggleSolid": "game:sounds/block/door",
  "swap": "game:sounds/block/planks",
  "rain": "game:sounds/environment/rain"
}
```

| Key | When it plays | Default |
|---|---|---|
| `toggle` | A pane opening or shutting | `game:sounds/effect/swoosh` |
| `toggleSolid` | The same, for panes with `sealsRoom: false` | `game:sounds/block/door` |
| `swap` | The wrench swap | the planks sound |
| `rain` | Rain heard through an open pane | silent |

### Items on the surfaces

| Setting | What it does |
|---|---|
| `surfaceFacingDeg` | Which way items face, by surface number: `{ "0": 90 }`. Only needed if the lib's guess is wrong - it works it out from the side of the block the surface is on. |
| `showSurfacesWhenStacked` | When your block stands on another display block, its surfaces close (they are usually blocked). List the surfaces that should stay usable: `[ 0 ]`. Left out: all close. |
| `noPlacementJitter` | `true`: items sit square, without the small random turn. Players can also turn this off for everything, and an item can opt out with `randYRotAngle: 0`. |
| `lockChiselledSurfaces` | Surface numbers. The **first** chiselled block put on one of these surfaces is fixed - it cannot be taken, turned or nudged, and drops only when the whole block is broken. Anything put there afterwards can be taken. For designs where a chiselled piece is part of the structure. |

### Weather (1.5.0 and later)

| Setting | What it does |
|---|---|
| `allowSnowCover` | `true`: the block takes the game's snow layer on top. Off by default, because it sat on shutters like a ledge. |
| `boardSnow` | `true`: a block with no glass in its shape takes snow on its boards even though nothing on it opens. A glassless block that opens, like a shutter, gets it automatically. |

### Swapping and drops

| Setting | What it does |
|---|---|
| `wrenchSwapTo` | Sprint + right-click with a wrench turns the block into this one, in place, keeping its facing - only while it is empty and every pane is shut. `{state}` (or any variant group) is filled from the current block. **Write the domain** (`yourmod:...`) or it looks in `game:`. For a ring of more than two, point each block at the next. A list is a fallback list (first that exists is used), not a cycle. |
| `dropsAs` | What the block drops when broken - for a block that should only ever drop its closed or plain version. Write the domain; `{state}` works here too. |

### Old names, still read

| Setting | What it is |
|---|---|
| `legacySegment` | Marks an old upper section of a chained tall window, so worlds from before 1.2.0 convert it into the new one-block window. Not for new blocks. |

### The full example

A shop window with a leaf that swings out and a drawer under the sill, using most of the settings above. Only `code`, `class` and `entityClass` are required.

```json
{
  "code": "shopwindow",
  "class": "BlockUniversalDisplay",
  "entityClass": "BEUniversalDisplay",
  "variantgroups": [ { "code": "state", "states": [ "closed", "open" ] } ],
  "shape": {
    "base": "yourmod:block/shopwindow",
    "ignoreElements": [ "psurface0-w16-h7-d7-windowdisplay" ]
  },
  "behaviors": [
    { "name": "DisplaySurfaces" },
    { "name": "UDAutoBoxes", "properties": {
        "panes": [ { "pane": 0, "fallback": { "animOpen": "open90", "animClose": "close90" } } ] } },
    { "name": "UDMaterials", "properties": {
        "slots": { "wood": { "frame": "planks" }, "glass": { "glass": "pane" } },
        "fixed": { "handle": "game:block/metal/ingot/brass" },
        "describe": [ "wood", "glass" ] } }
  ],
  "entityBehaviors": [ { "name": "UDMaterials" } ],
  "attributes": {
    "canOpen": true,
    "animatedElements": [ "Leaf", "Drawer" ],
    "frameBoxGroups": [
      { "animOpen": "open", "animClose": "close" },
      {
        "animOpen": "pullout", "animClose": "pushin",
        "openLabel": "Pull out", "closeLabel": "Push in",
        "openSound": "game:sounds/block/chestopen", "closeSound": "game:sounds/block/chestclose",
        "animSpeed": 2,
        "autoCloseSeconds": 10,
        "openState": "Pulled out", "closedState": "Pushed in",
        "boxStaysShut": true,
        "sealsRoom": false
      }
    ],
    "displaySounds": {
      "toggle": "game:sounds/effect/swoosh",
      "toggleSolid": "game:sounds/block/door",
      "swap": "game:sounds/block/planks",
      "rain": "game:sounds/environment/rain"
    },
    "surfaceFacingDeg": { "0": 0 },
    "showSurfacesWhenStacked": [ 0 ],
    "noPlacementJitter": true,
    "lockChiselledSurfaces": [ 0 ],
    "wrenchSwapTo": "yourmod:shopwindowwide-{state}",
    "dropsAs": "yourmod:shopwindow-closed"
  },
  "creativeInventoryStacksByType": {
    "*-closed": [ {
      "tabs": [ "general" ],
      "stacks": [ { "type": "block", "code": "shopwindow-closed",
                    "attributes": { "types": { "wood": "oak", "glass": "plain" } } } ]
    } ]
  },
  "drawtype": "JSON",
  "lightAbsorption": 0,
  "sideopaque": { "all": false }
}
```

Pane 0 (the leaf) seals the room, so the block has `closed` / `open` variants. Pane 1 (the drawer) has `sealsRoom: false`, so opening it never swaps the block.

---

## Levitating displays

*(1.5.0 and later)*

Add `"udlLevitatingDisplay": true` to any display block's attributes, and the one item directly on top of it hovers, turning and bobbing.

- Placed as a block: the one item on its own surface floats, centred.
- Stood on another display's surface: the item stacked on it floats.
- Nothing stacks on a floating item. Players can tune each one with Sneak + right-click and an empty hand.

All optional block attributes:

| Setting | What it does | Default |
|---|---|---|
| `levitateRiseVoxels` | How high the item rests above the base (0 to 16). | 2.5 |
| `levitateBobVoxels` | How far it bobs (0 to 8). | 0.5 |
| `levitateBobSeconds` | How long one bob takes. | 2 |
| `levitateTurnSeconds` | How long one full turn takes. Negative turns the other way; 0 = no turning. | 9 |
| `levitateEaseSeconds` | How long it takes to ease up when placed. | 1 |
| `levitateTiltDeg` / `levitateTiltForwardDeg` | Lean side to side, and back and forward (-90 to 90). | 0 |
| `levitatePlaceHelp` / `levitateTakeHelp` | Lang keys for the interaction help. | the game's ground storage lines |

---

## For C# mods

You don't need any of this for a JSON-only mod.

**Listen for panes opening or shutting** - on the server and on each player's game as the change arrives:

```csharp
BEUniversalDisplay.PaneChanged += (be, pane, open) => { /* be.Pos, pane number, open or shut */ };
```

An error in your listener is logged and does not break the block. The event is static, so unsubscribe in your mod system's `Dispose`.

**Items that react on a display** (1.5.0+): an item that implements the game's `IContainedInteractable` is asked first when it is clicked on a display, and its `GetContainedInteractionHelp` lines show in the block's help. Desk Picture Frame Plus uses this to choose a frame's picture while it sits on a shelf.

---

## Shipping your mod

**Mods with blocks need the dependency.** A blocktype that uses `BlockUniversalDisplay`, `BEUniversalDisplay` or the lib's behaviours does not load without the lib, so list `universaldisplaylib` in your `modinfo.json` dependencies.

**Mods with only item patches do not.** A `displayable` entry does nothing for players without the lib - the game never reads it - so a mod that only adds display settings to items can ship without depending on the lib. This is how Window Display Patches covers dozens of mods.

**Patches that target another mod need `dependsOn`:**

```json
"dependsOn": [ { "modid": "thatmod" } ]
```

Without it, players who don't have that mod get an error. With it, the patch is skipped quietly.

Before you release:

- The lib must be installed on **both** the server and every client.
- Test a pane's room check with something beside it, and a tall block with something above it - a model alone can't show you those two cases.

---

## Common mistakes

| Problem | Likely cause |
|---|---|
| My block is blank / white | Model Creator emptied `"textures": {}` on export. Put your textures back in the shape file. |
| A strange cube shows on my block | The `psurface` cube is not listed in `ignoreElements`. |
| A pane does not open | The animation **code** in `animOpen` is wrong (you used the name, or a typo), or the moving element is missing from `animatedElements`. |
| A pane says it has no room | Something is in its swing. Move it, or add a `UDAutoBoxes` fallback. |
| My item patch does nothing | The category key in the patch (`displayable.box`) does not match the surface name ending (`...-box`). |
| Vanilla shelves broke for an item | You used `"op": "add"` instead of `"op": "addmerge"`. |
| Can't put items in a drawer | The drawer must be open to place or take items. |
| `wrenchSwapTo` / `dropsAs` does nothing | The domain is missing - write `yourmod:...`. |
| A setting does nothing | Check the version it needs (marked in this guide) against the lib version players have, and the number in your `modinfo.json`. |
| Material block shows the default texture | The texture code in `slots` doesn't match the one in your shape, or the material has no texture for that role. |
| Material block has no materials at all | Your mod has no materials list for that kind, and no other installed mod has one. Add `config/universaldisplay/materials/<kind>.json` to your mod. |
| Crafting makes a separate recipe per plank | Remove `"name"` from the wildcard ingredient. |
| Players get errors about a missing mod | A patch targets another mod without `dependsOn`. |
