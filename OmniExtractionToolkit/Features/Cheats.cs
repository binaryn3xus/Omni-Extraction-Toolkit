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

        // --- SHARED UPGRADES ---
        [HarmonyPatch(typeof(PunManager))]
        public static class SharedUpgrades_Patch
        {
            private static bool _syncing = false;
            private static bool ShouldSync => OmniExtractionToolkitPlugin.ShareUpgrades.Value && !_syncing && PhotonNetwork.InRoom && PhotonNetwork.IsMasterClient;

            private static void SyncToAll(string _steamID, int value, string upgradeName, Action<string, int> localApply)
            {
                if (string.IsNullOrEmpty(_steamID) || PunManager.instance == null) return;
                PhotonView pv = PunManager.instance.GetComponent<PhotonView>();
                if (pv == null) return;

                List<PlayerAvatar> players = SemiFunc.PlayerGetList();
                if (players == null) return;

                _syncing = true;
                try
                {
                    foreach (PlayerAvatar player in players)
                    {
                        if (player == null) continue;
                        string targetID = SemiFunc.PlayerGetSteamID(player);
                        if (!string.IsNullOrEmpty(targetID) && targetID != _steamID)
                        {
                            // 1. Update the host's local state for this player
                            localApply(targetID, value);

                            // 2. Broadcast via PunManager's master-only [PunRPC] TesterUpgradeCommandRPC
                            //    (UpgradePlayer* methods are no longer [PunRPC] in current R.E.P.O.)
                            pv.RPC("TesterUpgradeCommandRPC", RpcTarget.Others, new object[] { targetID, upgradeName, value });
                        }
                    }

                    if (StatsUI.instance != null)
                    {
                        StatsUI.instance.Fetch();
                    }
                }
                finally
                {
                    _syncing = false;
                }
            }

            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerHealth")] static void H_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareHealth.Value) SyncToAll(_steamID, value, "Health", (id, v) => PunManager.instance.UpgradePlayerHealth(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerEnergy")] static void E_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareEnergy.Value) SyncToAll(_steamID, value, "Stamina", (id, v) => PunManager.instance.UpgradePlayerEnergy(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerSprintSpeed")] static void S_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareSprint.Value) SyncToAll(_steamID, value, "Speed", (id, v) => PunManager.instance.UpgradePlayerSprintSpeed(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerGrabStrength")] static void GS_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareGrabStrength.Value) SyncToAll(_steamID, value, "Strength", (id, v) => PunManager.instance.UpgradePlayerGrabStrength(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerGrabRange")] static void GR_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareGrabRange.Value) SyncToAll(_steamID, value, "Range", (id, v) => PunManager.instance.UpgradePlayerGrabRange(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerExtraJump")] static void J_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareExtraJump.Value) SyncToAll(_steamID, value, "ExtraJump", (id, v) => PunManager.instance.UpgradePlayerExtraJump(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerTumbleLaunch")] static void T_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareTumble.Value) SyncToAll(_steamID, value, "Launch", (id, v) => PunManager.instance.UpgradePlayerTumbleLaunch(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerTumbleClimb")] static void TC_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareTumbleClimb.Value) SyncToAll(_steamID, value, "TumbleClimb", (id, v) => PunManager.instance.UpgradePlayerTumbleClimb(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerTumbleWings")] static void TW_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareTumbleWings.Value) SyncToAll(_steamID, value, "TumbleWings", (id, v) => PunManager.instance.UpgradePlayerTumbleWings(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerCrouchRest")] static void CR_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareCrouchRest.Value) SyncToAll(_steamID, value, "CrouchRest", (id, v) => PunManager.instance.UpgradePlayerCrouchRest(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradePlayerThrowStrength")] static void TS_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareThrowStrength.Value) SyncToAll(_steamID, value, "Throw", (id, v) => PunManager.instance.UpgradePlayerThrowStrength(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradeMapPlayerCount")] static void MPC_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareMapPlayerCount.Value) SyncToAll(_steamID, value, "MapPlayerCount", (id, v) => PunManager.instance.UpgradeMapPlayerCount(id, v)); }
            [HarmonyPostfix] [HarmonyPatch("UpgradeDeathHeadBattery")] static void DHB_P(string _steamID, int value) { if (ShouldSync && OmniExtractionToolkitPlugin.ShareDeathHeadBattery.Value) SyncToAll(_steamID, value, "DeathHeadBattery", (id, v) => PunManager.instance.UpgradeDeathHeadBattery(id, v)); }
        }
    }
}
