# 💎 Omni-Extraction Toolkit

The ultimate quality-of-life and cheat suite for R.E.P.O. Modernize your HUD, sync your team, and maximize your profits.

---

## 🕹️ Quick Controls
* **Manual Scan**: Press **`F`** to ping all nearby valuables and discoverables.
* **Instant Heal**: Press **`H`** to instantly refill your health to 100%.
* **Smart Input**: Hotkeys automatically ignore keypresses while typing in chat, menus, or the debug console.
* **Configuration**: All features and hotkeys can be toggled or remapped in the **REPOConfig** menu.

---

## 🚀 Key Features

### 🔍 Tactical Scanner
* **Manual Ping**: Instantly highlight nearby valuables and custom discoverables with gold brackets (deduplicated per item).
* **Range Boost**: Extends the vanilla Valuable Tracker tool range to **500m**.
* **Team Safe**: Pings are local-only—no cluttering your friends' screens.

### 📊 Dynamic HUD & Item Values
* **Live Map Stats**: Tracks **Haul**, **Round Goal**, and **Map Total** (total loot value).
* **Network Synced**: Map Total and Goal stay accurate for clients, even when the Host buffs loot.
* **Hover & Held Readouts**: Displays the name and `$value` of valuables you hover over or hold, plus shop item prices while in the shop.
* **Smart Hide**: HUD automatically hides in menus, intros, and loading screens.

---

## ⚡ Client-Side Tweaks
* **Infinite Resources**: Optional infinite Health (synced to teammates), Battery/Ammo, and Stamina.
* **Instant Heal Hotkey**: Refill health on demand with a configurable keybind.
* **Mobility**: Adjustable Jump Height multiplier (leaves vanilla jump untouched at `1.0x`).

---

## 👑 Host-Only Features (Multiplayer Ready)

### 👥 Shared Upgrades
* **Team Equalization**: Automatically keeps the **entire lobby** synced to the highest level for each enabled upgrade—including late-joiners and vanilla (unmodded) teammates.
* **All 13 Upgrades Supported**: Granular toggles for Health, Energy, Sprint Speed, Grab Strength, Grab Range, Extra Jump, Tumble Launch, Tumble Climb, Tumble Wings, Crouch Rest, Throw Strength, Map Player Count, and Death Head Battery.

### 🛒 Cart Shrinking
* **Space Saver**: Valuables shrink smoothly when placed in carts, letting you fit significantly more loot.
* **Synced Visuals**: Host settings sync via Photon Room Properties so all modded teammates see matching shrunk items.
* **Physics Safe**: Uses native weight/damping overrides, cart-relative velocity clamping (safe while sprinting), and collision protection while resizing so loot won't shatter or spill out.
* **Weight Reduction**: Optional toggle to make shrunk items proportionally lighter while staying easy to grab out of the cart.

### 😈 Loot Damage Multiplier
* **Custom Fragility**: Scale valuable damage down to `0x` (indestructible), or set it negative to **increase item value** when damaged. Works in both singleplayer and multiplayer (synced to all clients).

---

## 🛠️ Installation
1. Install **BepInExPack** (`BepInEx-BepInExPack`), **REPOModding-REPOConfig**, and **REPOModding-MenuLib** (note: the older `nickklmao` packages are deprecated).
2. Drop `OmniExtractionToolkit.dll` into `REPO/BepInEx/plugins/` (or install via Thunderstore Mod Manager / r2modman).
3. Configure your settings in the in-game **Mods** menu.
