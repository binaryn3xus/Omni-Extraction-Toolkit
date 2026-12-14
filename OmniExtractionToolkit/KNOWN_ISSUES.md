# Known Issues - Omni-Extraction Toolkit

This list tracks currently identified bugs, logical quirks, and technical limitations.

### 🐛 Current Issues

* __None Currently Confirmed__ *(Cart Shrink visual synchronization was updated to broadcast Host settings via Photon Room Properties; requires modded clients to see visual shrinking in multiplayer.)*

### ⚙️ Technical Limitations
* **Physical Transformations:** Weight reduction and velocity dampening are applied exclusively by the Host to ensure network physics stability. Visual Cart Shrink is synchronized via Photon Room Properties to all clients who also have the mod installed; vanilla clients without the mod will still see normal-sized items.
* **Physical Tracker Range:** The 500m range boost is strictly for the *Valuable* version of the physical Item Tracker tool. Other variants (e.g., Enemy Tracker) remain at vanilla settings.
* **Scan Visualization:** The manual scan (`F`) uses local-only brackets. If another player picks up the item you scanned, the brackets will disappear correctly, but they won't see your ping.
* **Infinite Health:** This cheat refills your health to 100% every frame. While you won't die from normal damage, scripted "Instant Kills" (like being swallowed by certain monsters or falling out of bounds) may still trigger a death.

### 📝 To-Do / Future Fixes

__None Right Now__
