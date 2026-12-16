using HarmonyLib;
using UnityEngine;
using System;
using System.Collections.Generic;
using Photon.Pun;
using OmniExtractionToolkit;

namespace OmniExtractionToolkit.Features
{
    public static class CheatPatches
    {
        // --- INFINITE HEALTH & MANUAL HEAL ---
        [HarmonyPatch(typeof(PlayerHealth), "Update")]
        public static class InfiniteHealth_Patch
        {
            static void Postfix(PlayerHealth __instance)
            {
                Traverse t = Traverse.Create(__instance);
                PlayerAvatar avatar = t.Field<PlayerAvatar>("playerAvatar").Value;

                // Ensure we only refill the local player's health
                if (avatar != null && Traverse.Create(avatar).Field<bool>("isLocal").Value)
                {
                    bool infiniteOn = OmniExtractionToolkitPlugin.InfiniteHealth.Value;
                    bool canUseHotkey = !SemiFunc.MenuLevel()
                        && SemiFunc.NoTextInputsActive()
                        && GameDirector.instance != null
                        && GameDirector.instance.currentState == GameDirector.gameState.Main
                        && (MenuManager.instance == null || Traverse.Create(MenuManager.instance).Field<int>("currentMenuState").Value == 1);
                    bool hotkeyPressed = canUseHotkey && Input.GetKeyDown(OmniExtractionToolkitPlugin.HealKey.Value);

                    if (infiniteOn || hotkeyPressed)
                    {
                        int currentHealth = t.Field<int>("health").Value;
                        int maxHealth = t.Field<int>("maxHealth").Value;

                        if (currentHealth < maxHealth)
                        {
                            if (currentHealth > 0)
                            {
                                __instance.Heal(maxHealth - currentHealth, false);
                            }
                            else
                            {
                                t.Field("health").SetValue(maxHealth);
                            }
                        }
                    }
                }
            }
        }

        // --- LOOT DAMAGE & REVERSE DAMAGE ---
        [HarmonyPatch(typeof(PhysGrabObjectImpactDetector), "Break")]
        public static class LootDamage_Patch
        {
            static void Prefix(PhysGrabObjectImpactDetector __instance, ref float valueLost, bool _forceBreak)
            {
                // AUTHORITY FIX: Host/Singleplayer computes damage in Break() before broadcasting BreakRPC.
                // Modifying valueLost here keeps singleplayer and all multiplayer clients (even vanilla) in sync.
                if (!SemiFunc.IsMasterClientOrSingleplayer() || valueLost <= 0f) return;

                Traverse tDet = Traverse.Create(__instance);
                bool isIndestructible = tDet.Field<bool>("isIndestructible").Value;
                bool loseValue = __instance.isValuable && (_forceBreak || (!isIndestructible && !__instance.destroyDisable));
                if (!loseValue) return;

                ValuableObject valObj = tDet.Field<ValuableObject>("valuableObject").Value;
                if (valObj != null)
                {
                    float multiplier = OmniExtractionToolkitPlugin.DamageMultiplier.Value;
                    Traverse tVal = Traverse.Create(valObj);
                    float currentVal = tVal.Field<float>("dollarValueCurrent").Value;
                    float originalVal = tVal.Field<float>("dollarValueOriginal").Value;

                    if (multiplier < 0)
                    {
                        float scalingRatio = (originalVal > 0) ? (currentVal / originalVal) : 1f;
                        valueLost *= scalingRatio * multiplier;
                    }
                    else
                    {
                        valueLost *= multiplier;
                    }

                    float newVal = currentVal - valueLost;
                    if (newVal > 1000000000f)
                    {
                        valueLost = currentVal - 1000000000f;
                    }

                    if (RoundDirector.instance != null)
                    {
                        Traverse t = Traverse.Create(RoundDirector.instance);
                        long currentMax = t.Field<int>("haulGoalMax").Value;
                        long newMax = currentMax - (int)valueLost;

                        if (newMax > 2100000000) newMax = 2100000000;
                        if (newMax < 0) newMax = 0;

                        t.Field("haulGoalMax").SetValue((int)newMax);
                    }
                }
            }
        }

        // --- JUMP HEIGHT CHEAT ---
        [HarmonyPatch(typeof(PlayerController), "Update")]
        public static class JumpHeight_Patch
        {
            private static bool _applied = false;

            static void Postfix(PlayerController __instance)
            {
                float mult = OmniExtractionToolkitPlugin.JumpHeightMultiplier.Value;
                if (!Mathf.Approximately(mult, 1.0f))
                {
                    __instance.JumpForce = 20f * mult;
                    _applied = true;
                }
                else if (_applied)
                {
                    __instance.JumpForce = 20f;
                    _applied = false;
                }
            }
        }

        // --- INFINITE BATTERY / AMMO ---
        [HarmonyPatch(typeof(RoundDirector), "Update")]
        public static class InfiniteBattery_Patch
        {
            private static bool _applied = false;

            static void Postfix(RoundDirector __instance)
            {
                if (OmniExtractionToolkitPlugin.InfiniteBattery.Value)
                {
                    Traverse.Create(__instance).Field("debugInfiniteBattery").SetValue(true);
                    _applied = true;
                }
                else if (_applied)
                {
                    Traverse.Create(__instance).Field("debugInfiniteBattery").SetValue(false);
                    _applied = false;
                }
            }
        }

        // --- INFINITE STAMINA ---
        [HarmonyPatch(typeof(PlayerController), "Update")]
        public static class InfiniteStamina_Patch
        {
            private static bool _applied = false;

            static void Postfix(PlayerController __instance)
            {
                if (OmniExtractionToolkitPlugin.InfiniteStamina.Value)
                {
                    __instance.DebugEnergy = true;
                    _applied = true;
                }
                else if (_applied)
                {
                    __instance.DebugEnergy = false;
                    _applied = false;
                }
            }
        }

        // --- SHARED UPGRADES (HIGHEST-LEVEL TEAM EQUALIZATION + LATE-JOINER CATCH-UP) ---
        [HarmonyPatch(typeof(PunManager))]
        public static class SharedUpgrades_Patch
        {
            private static bool _syncing = false;
            private static float _nextPeriodicSyncTime = 0f;
            private static float _mainStateReadyTime = float.MaxValue;
            private static bool _wasInMainState = false;
            // Track by PlayerAvatar InstanceID (not steamID) so a player who disconnects and reconnects
            // mid-level always gets a fresh 2s settle window for their new avatar's LateStart()/Fetch().
            private static readonly Dictionary<int, float> _avatarFirstSeenTime = new Dictionary<int, float>();

            private static bool ShouldSync =>
                OmniExtractionToolkitPlugin.ShareUpgrades.Value &&
                !_syncing &&
                PhotonNetwork.InRoom &&
                PhotonNetwork.IsMasterClient;

            private static void EqualizeUpgrade(
                Dictionary<string, int> statDict,
                string upgradeName,
                Action<string, int> localApply,
                List<PlayerAvatar> players,
                PhotonView pv,
                bool requireSettle)
            {
                if (statDict == null) return;

                // Determine the highest upgrade level across all currently connected players
                int maxLevel = 0;
                foreach (PlayerAvatar player in players)
                {
                    if (player == null) continue;
                    string sid = SemiFunc.PlayerGetSteamID(player);
                    if (string.IsNullOrEmpty(sid)) continue;

                    if (statDict.TryGetValue(sid, out int lvl) && lvl > maxLevel)
                    {
                        maxLevel = lvl;
                    }
                }

                if (maxLevel <= 0) return;

                bool anyUpdated = false;
                float now = Time.time;
                HashSet<string> processedSteamIDs = new HashSet<string>();

                foreach (PlayerAvatar player in players)
                {
                    if (player == null) continue;
                    string targetID = SemiFunc.PlayerGetSteamID(player);
                    if (string.IsNullOrEmpty(targetID) || !processedSteamIDs.Add(targetID)) continue;

                    // When running periodic catch-up, wait 2s after this PlayerAvatar instance is first seen
                    // so its LateStart()/Fetch()/PhysGrabber.LateStart() finishes reading initial StatsManager values.
                    if (requireSettle)
                    {
                        int avatarId = player.GetInstanceID();
                        if (!_avatarFirstSeenTime.TryGetValue(avatarId, out float seenAt))
                        {
                            _avatarFirstSeenTime[avatarId] = now;
                            continue;
                        }
                        if (now - seenAt < 2.0f) continue;
                    }

                    int current = statDict.TryGetValue(targetID, out int cur) ? cur : 0;
                    int delta = maxLevel - current;
                    if (delta > 0)
                    {
                        // 1. Update Host's local state & apply right away if Host is target
                        localApply(targetID, delta);

                        // 2. Broadcast exact delta via PunManager's master-only [PunRPC] TesterUpgradeCommandRPC
                        //    (works even for vanilla teammates without the mod!)
                        pv.RPC("TesterUpgradeCommandRPC", RpcTarget.Others, new object[] { targetID, upgradeName, delta });
                        anyUpdated = true;
                    }
                }

                if (anyUpdated && StatsUI.instance != null)
                {
                    StatsUI.instance.Fetch();
                }
            }

            private static void SyncSingleToHighest(Dictionary<string, int> statDict, string upgradeName, Action<string, int> localApply)
            {
                if (PunManager.instance == null || StatsManager.instance == null || statDict == null) return;
                PhotonView pv = PunManager.instance.GetComponent<PhotonView>();
                if (pv == null) return;

                List<PlayerAvatar> players = SemiFunc.PlayerGetList();
                if (players == null || players.Count <= 1) return;

                _syncing = true;
                try
                {
                    EqualizeUpgrade(statDict, upgradeName, localApply, players, pv, requireSettle: false);
                }
                finally
                {
                    _syncing = false;
                }
            }

            [HarmonyPostfix]
            [HarmonyPatch("Update")]
            private static void PeriodicEqualizeCheck()
            {
                bool inMain = GameDirector.instance != null &&
                              GameDirector.instance.currentState == GameDirector.gameState.Main &&
                              !SemiFunc.MenuLevel() &&
                              !SemiFunc.RunIsTutorial() &&
                              LevelGenerator.Instance != null &&
                              LevelGenerator.Instance.Generated &&
                              StatsManager.instance != null &&
                              StatsManager.instance.statsSynced;

                if (!inMain)
                {
                    if (_wasInMainState)
                    {
                        _wasInMainState = false;
                        _mainStateReadyTime = float.MaxValue;
                        _avatarFirstSeenTime.Clear();
                    }
                    return;
                }

                float now = Time.time;
                if (!_wasInMainState)
                {
                    _wasInMainState = true;
                    _mainStateReadyTime = now + 2.0f;
                    _avatarFirstSeenTime.Clear();
                }

                if (!ShouldSync || now < _mainStateReadyTime || now < _nextPeriodicSyncTime) return;
                _nextPeriodicSyncTime = now + 2.0f;

                if (PunManager.instance == null || StatsManager.instance == null) return;
                PhotonView pv = PunManager.instance.GetComponent<PhotonView>();
                if (pv == null) return;

                List<PlayerAvatar> players = SemiFunc.PlayerGetList();
                if (players == null || players.Count <= 1) return;

                // Track active PlayerAvatar instance IDs and prune disconnected ones
                HashSet<int> activeAvatarIds = new HashSet<int>();
                foreach (PlayerAvatar player in players)
                {
                    if (player == null) continue;
                    string sid = SemiFunc.PlayerGetSteamID(player);
                    if (string.IsNullOrEmpty(sid)) continue;

                    int avatarId = player.GetInstanceID();
                    activeAvatarIds.Add(avatarId);
                    if (!_avatarFirstSeenTime.ContainsKey(avatarId))
                    {
                        _avatarFirstSeenTime[avatarId] = now;
                    }
                }

                if (_avatarFirstSeenTime.Count > activeAvatarIds.Count)
                {
                    List<int> staleIds = new List<int>();
                    foreach (int id in _avatarFirstSeenTime.Keys)
                    {
                        if (!activeAvatarIds.Contains(id)) staleIds.Add(id);
                    }
                    foreach (int id in staleIds) _avatarFirstSeenTime.Remove(id);
                }

                StatsManager sm = StatsManager.instance;
                _syncing = true;
                try
                {
                    if (OmniExtractionToolkitPlugin.ShareHealth.Value) EqualizeUpgrade(sm.playerUpgradeHealth, "Health", (id, v) => PunManager.instance.UpgradePlayerHealth(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareEnergy.Value) EqualizeUpgrade(sm.playerUpgradeStamina, "Stamina", (id, v) => PunManager.instance.UpgradePlayerEnergy(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareSprint.Value) EqualizeUpgrade(sm.playerUpgradeSpeed, "Speed", (id, v) => PunManager.instance.UpgradePlayerSprintSpeed(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareGrabStrength.Value) EqualizeUpgrade(sm.playerUpgradeStrength, "Strength", (id, v) => PunManager.instance.UpgradePlayerGrabStrength(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareGrabRange.Value) EqualizeUpgrade(sm.playerUpgradeRange, "Range", (id, v) => PunManager.instance.UpgradePlayerGrabRange(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareExtraJump.Value) EqualizeUpgrade(sm.playerUpgradeExtraJump, "ExtraJump", (id, v) => PunManager.instance.UpgradePlayerExtraJump(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareTumble.Value) EqualizeUpgrade(sm.playerUpgradeLaunch, "Launch", (id, v) => PunManager.instance.UpgradePlayerTumbleLaunch(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareTumbleClimb.Value) EqualizeUpgrade(sm.playerUpgradeTumbleClimb, "TumbleClimb", (id, v) => PunManager.instance.UpgradePlayerTumbleClimb(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareTumbleWings.Value) EqualizeUpgrade(sm.playerUpgradeTumbleWings, "TumbleWings", (id, v) => PunManager.instance.UpgradePlayerTumbleWings(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareCrouchRest.Value) EqualizeUpgrade(sm.playerUpgradeCrouchRest, "CrouchRest", (id, v) => PunManager.instance.UpgradePlayerCrouchRest(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareThrowStrength.Value) EqualizeUpgrade(sm.playerUpgradeThrow, "Throw", (id, v) => PunManager.instance.UpgradePlayerThrowStrength(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareMapPlayerCount.Value) EqualizeUpgrade(sm.playerUpgradeMapPlayerCount, "MapPlayerCount", (id, v) => PunManager.instance.UpgradeMapPlayerCount(id, v), players, pv, true);
                    if (OmniExtractionToolkitPlugin.ShareDeathHeadBattery.Value) EqualizeUpgrade(sm.playerUpgradeDeathHeadBattery, "DeathHeadBattery", (id, v) => PunManager.instance.UpgradeDeathHeadBattery(id, v), players, pv, true);
                }
                finally
                {
                    _syncing = false;
                }
            }

            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerHealth")] static void H_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareHealth.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeHealth, "Health", (id, v) => PunManager.instance.UpgradePlayerHealth(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerEnergy")] static void E_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareEnergy.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeStamina, "Stamina", (id, v) => PunManager.instance.UpgradePlayerEnergy(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerSprintSpeed")] static void S_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareSprint.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeSpeed, "Speed", (id, v) => PunManager.instance.UpgradePlayerSprintSpeed(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerGrabStrength")] static void GS_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareGrabStrength.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeStrength, "Strength", (id, v) => PunManager.instance.UpgradePlayerGrabStrength(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerGrabRange")] static void GR_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareGrabRange.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeRange, "Range", (id, v) => PunManager.instance.UpgradePlayerGrabRange(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerExtraJump")] static void J_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareExtraJump.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeExtraJump, "ExtraJump", (id, v) => PunManager.instance.UpgradePlayerExtraJump(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerTumbleLaunch")] static void T_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareTumble.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeLaunch, "Launch", (id, v) => PunManager.instance.UpgradePlayerTumbleLaunch(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerTumbleClimb")] static void TC_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareTumbleClimb.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeTumbleClimb, "TumbleClimb", (id, v) => PunManager.instance.UpgradePlayerTumbleClimb(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerTumbleWings")] static void TW_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareTumbleWings.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeTumbleWings, "TumbleWings", (id, v) => PunManager.instance.UpgradePlayerTumbleWings(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerCrouchRest")] static void CR_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareCrouchRest.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeCrouchRest, "CrouchRest", (id, v) => PunManager.instance.UpgradePlayerCrouchRest(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerThrowStrength")] static void TS_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareThrowStrength.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeThrow, "Throw", (id, v) => PunManager.instance.UpgradePlayerThrowStrength(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradeMapPlayerCount")] static void MPC_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareMapPlayerCount.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeMapPlayerCount, "MapPlayerCount", (id, v) => PunManager.instance.UpgradeMapPlayerCount(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradeDeathHeadBattery")] static void DHB_P(int value) { if (value > 0 && ShouldSync && OmniExtractionToolkitPlugin.ShareDeathHeadBattery.Value && StatsManager.instance != null) SyncSingleToHighest(StatsManager.instance.playerUpgradeDeathHeadBattery, "DeathHeadBattery", (id, v) => PunManager.instance.UpgradeDeathHeadBattery(id, v)); }
        }
    }
}
