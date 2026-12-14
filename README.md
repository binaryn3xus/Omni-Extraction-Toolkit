# R.E.P.O. Modding Suite by binaryn3xus

Welcome to the central repository for my R.E.P.O. modding projects. This workspace contains source code, assets, and automated packaging tools for all my current and future contributions to the community.

---

## 📂 Project Directory

### [💎 Omni-Extraction Toolkit](./OmniExtractionToolkit/)
The ultimate salvage suite. Modernizes the R.E.P.O. interface and gameplay with tactical scanning, dynamic HUD tracking, and team synchronization.
* **Status:** Active (v1.0.2)
* **Type:** Hybrid (Client/Host)
* [KNOWN ISSUES](OmniExtractionToolkit\KNOWN_ISSUES.md)

### [🧪 Future Mod Placeholder]
*Reserved for future creative salvage tools.*

---

## 🛠️ Developer Tools

* **`ExtractGameSource.ps1`**: A PowerShell script to quickly decompile the latest installed R.E.P.O. `Assembly-CSharp.dll` into `/GameSource` using `dnSpy.Console.exe` (with `ilspycmd` fallback). Automatically skips re-extraction if the game DLL hasn't changed.
  * Usage: `.\ExtractGameSource.ps1` (or `.\ExtractGameSource.ps1 -Force` / `-IncludeFirstpass`)
* **`ValidateMod.ps1`**: Offline IL, Harmony patch, `Traverse` reflection, Photon `[PunRPC]`, and Thunderstore dependency validator—verifies your compiled mod (or your entire Thunderstore profile) against the installed game DLLs without launching Unity.
  * Usage: `.\ValidateMod.ps1 -CheckDeps` or `.\ValidateMod.ps1 -ValidateProfile`
* **`PackageMod.ps1`**: A PowerShell script to automate the building and packaging of mods into Thunderstore-ready `.zip` files.
  * Usage: `.\PackageMod.ps1 -Build`

---

## 📥 Community Links
* [binaryn3xus on Thunderstore](https://thunderstore.io/c/repo/p/BinaryN3xus/)
* [Official R.E.P.O. Game](https://store.steampowered.com/app/2844220/REPO/)

---
*“Extract everything. Leave nothing behind.”*
