using HarmonyLib;
using UnityEngine;
using Photon.Pun;
using ExitGames.Client.Photon;
using System.Collections.Generic;
using OmniExtractionToolkit;

namespace OmniExtractionToolkit.Features
{
    public class CartShrinkComponent : MonoBehaviour
    {
        private const string PropShrinkEnabled = "OmniShrinkEnabled";
        private const string PropShrinkFactor = "OmniShrinkFactor";
        private const string PropShrinkSpeed = "OmniShrinkSpeed";
        private const string PropShrinkField = "OmniShrinkField";

        private const float MinReducedMass = 0.25f;
        private const float ExitHysteresisMargin = 0.15f;
        private const float ShrinkProtectionTime = 0.25f;
        private const float ExpandProtectionTime = 0.35f;
        private const float MaxRelativeLinearVelocity = 1.5f;
        private const float MaxAngularVelocity = 4.0f;

        private PhysGrabObject pObj;
        private RoomVolumeCheck roomVolumeCheck;
        private PhysGrabCart currentCart;
        private Vector3 originalScale;
        private Vector3 originalDetectionSize;
        private bool isShrunk = false;
        private bool materialsModified = false;
        private Rigidbody rb;
        private float originalDrag;
        private float originalAngularDrag;
        private readonly Dictionary<Collider, PhysicsMaterial> originalMaterials = new Dictionary<Collider, PhysicsMaterial>();

        private static readonly List<PhysGrabCart> activeCarts = new List<PhysGrabCart>();
        private static float lastCartScan = -10f;
        private static float lastPropSync = -10f;
        private static PhysicsMaterial zeroBounceMaterial;

        private static PhysicsMaterial GetZeroBounceMaterial()
        {
            if (zeroBounceMaterial == null)
            {
                zeroBounceMaterial = new PhysicsMaterial("OmniShrinkZeroBounce")
                {
                    bounciness = 0f,
                    bounceCombine = PhysicsMaterialCombine.Minimum,
                    dynamicFriction = 0.6f,
                    staticFriction = 0.6f
                };
            }
            return zeroBounceMaterial;
        }

        private static bool IsPhysicsAuthority()
        {
            return !PhotonNetwork.InRoom || PhotonNetwork.IsMasterClient;
        }

        private static void GetSyncedShrinkSettings(out bool enabled, out float factor, out float speed, out float fieldScale)
        {
            if (!PhotonNetwork.InRoom || PhotonNetwork.CurrentRoom == null)
            {
                enabled = OmniExtractionToolkitPlugin.EnableCartShrink.Value;
                factor = OmniExtractionToolkitPlugin.CartShrinkFactor.Value;
                speed = OmniExtractionToolkitPlugin.CartShrinkSpeed.Value;
                fieldScale = OmniExtractionToolkitPlugin.CartShrinkFieldSize.Value;
                return;
            }

            if (PhotonNetwork.IsMasterClient)
            {
                enabled = OmniExtractionToolkitPlugin.EnableCartShrink.Value;
                factor = OmniExtractionToolkitPlugin.CartShrinkFactor.Value;
                speed = OmniExtractionToolkitPlugin.CartShrinkSpeed.Value;
                fieldScale = OmniExtractionToolkitPlugin.CartShrinkFieldSize.Value;

                if (Time.time - lastPropSync >= 0.5f)
                {
                    lastPropSync = Time.time;
                    var roomProps = PhotonNetwork.CurrentRoom.CustomProperties;
                    bool needsUpdate = false;
                    Hashtable patch = new Hashtable();

                    if (!roomProps.TryGetValue(PropShrinkEnabled, out object curEnabled) || !(curEnabled is bool b) || b != enabled)
                    {
                        patch[PropShrinkEnabled] = enabled;
                        needsUpdate = true;
                    }
                    if (!roomProps.TryGetValue(PropShrinkFactor, out object curFactor) || !(curFactor is float f) || !Mathf.Approximately(f, factor))
                    {
                        patch[PropShrinkFactor] = factor;
                        needsUpdate = true;
                    }
                    if (!roomProps.TryGetValue(PropShrinkSpeed, out object curSpeed) || !(curSpeed is float s) || !Mathf.Approximately(s, speed))
                    {
                        patch[PropShrinkSpeed] = speed;
                        needsUpdate = true;
                    }
                    if (!roomProps.TryGetValue(PropShrinkField, out object curField) || !(curField is float fs) || !Mathf.Approximately(fs, fieldScale))
                    {
                        patch[PropShrinkField] = fieldScale;
                        needsUpdate = true;
                    }

                    if (needsUpdate)
                    {
                        PhotonNetwork.CurrentRoom.SetCustomProperties(patch);
                    }
                }
                return;
            }

            // Non-host client: pull authoritative Host settings from Room Properties.
            // If Host does not have the mod, defaults to disabled so items never desync.
            var props = PhotonNetwork.CurrentRoom.CustomProperties;
            enabled = props.TryGetValue(PropShrinkEnabled, out object eObj) && eObj is bool eVal && eVal;
            factor = (props.TryGetValue(PropShrinkFactor, out object fObj) && fObj is float fVal) ? fVal : 0.3f;
            speed = (props.TryGetValue(PropShrinkSpeed, out object sObj) && sObj is float sVal) ? sVal : 3.0f;
            fieldScale = (props.TryGetValue(PropShrinkField, out object fsObj) && fsObj is float fsVal) ? fsVal : 1.25f;
        }

        private void Start()
        {
            pObj = GetComponent<PhysGrabObject>();
            rb = GetComponent<Rigidbody>();
            roomVolumeCheck = GetComponent<RoomVolumeCheck>();

            originalScale = transform.localScale;

            if (roomVolumeCheck != null)
            {
                originalDetectionSize = roomVolumeCheck.currentSize;
            }

            if (pObj != null)
            {
                Traverse tObj = Traverse.Create(pObj);
                originalDrag = tObj.Field<float>("dragOriginal").Value;
                originalAngularDrag = tObj.Field<float>("angularDragOriginal").Value;
            }
            else if (rb != null)
            {
                originalDrag = rb.linearDamping;
                originalAngularDrag = rb.angularDamping;
            }

            // Cache original sharedMaterial per collider so we restore cleanly without leaking instances
            foreach (var col in GetComponentsInChildren<Collider>())
            {
                if (col != null && !originalMaterials.ContainsKey(col))
                {
                    originalMaterials[col] = col.sharedMaterial;
                }
            }
        }

        private void OnDisable()
        {
            RestoreOriginalMaterials();
            currentCart = null;
        }

        private void OnDestroy()
        {
            RestoreOriginalMaterials();
            currentCart = null;
        }

        private void GrantTransitionProtection(float graceSeconds)
        {
            if (!IsPhysicsAuthority() || pObj == null) return;
            float currentTimer = Traverse.Create(pObj).Field<float>("timerAlterIndestructible").Value;
            if (currentTimer < graceSeconds)
            {
                pObj.OverrideIndestructible(graceSeconds);
            }
        }

        private void Update()
        {
            if (pObj == null || pObj.dead)
            {
                currentCart = null;
                return;
            }

            GetSyncedShrinkSettings(out bool shrinkEnabled, out float shrinkFactor, out float shrinkSpeed, out float fieldScale);
            bool isAuthority = IsPhysicsAuthority();

            // 1. Periodically update list of carts on the map
            if (Time.time - lastCartScan > 3f)
            {
                activeCarts.Clear();
                activeCarts.AddRange(FindObjectsByType<PhysGrabCart>(FindObjectsSortMode.None));
                lastCartScan = Time.time;
            }

            // 2. Check if we are inside any cart's storage area (with exit hysteresis to prevent rim flickering)
            PhysGrabCart matchedCart = null;
            if (shrinkEnabled || (isAuthority && OmniExtractionToolkitPlugin.EnableWeightReduction.Value) || isShrunk || materialsModified)
            {
                float margin = (isShrunk || materialsModified) ? ExitHysteresisMargin : 0f;
                float maxCullDist = Mathf.Max(6f, 5.5f * fieldScale + margin + 1f);

                foreach (var cart in activeCarts)
                {
                    if (cart == null || cart.gameObject == null) continue;

                    Transform storageArea = Traverse.Create(cart).Field<Transform>("inCart").Value;
                    if (storageArea == null) continue;

                    if (Vector3.Distance(transform.position, storageArea.position) > maxCullDist) continue;

                    Vector3 localPos = storageArea.InverseTransformPoint(transform.position);
                    if (Mathf.Abs(localPos.x) <= 1.2f * fieldScale + margin &&
                        Mathf.Abs(localPos.z) <= 1.5f * fieldScale + margin &&
                        localPos.y >= -0.5f * fieldScale - margin &&
                        localPos.y <= 5.0f * fieldScale + margin)
                    {
                        matchedCart = cart;
                        break;
                    }
                }
            }

            currentCart = matchedCart;
            bool inAnyCart = matchedCart != null;

            // 3. Apply/Reset Visual Shrink (Synced on Host and Modded Clients)
            if (shrinkEnabled && inAnyCart)
            {
                ApplyShrink(shrinkFactor, shrinkSpeed);
            }
            else if (isShrunk)
            {
                ResetScale(shrinkSpeed);
            }

            // 4. Apply/Reset Weight Reduction & Anti-Bounce Physics (Host / Singleplayer Authority Only)
            if (isAuthority)
            {
                if (OmniExtractionToolkitPlugin.EnableWeightReduction.Value && inAnyCart)
                {
                    ApplyWeightReduction(shrinkFactor);
                }
                else if (materialsModified)
                {
                    RestoreOriginalMaterials();
                }
            }
        }

        private void ApplyShrink(float factor, float speed)
        {
            Vector3 targetScale = originalScale * factor;

            if (Vector3.Distance(transform.localScale, targetScale) > 0.001f)
            {
                // Protect item from collision damage while colliders resize
                GrantTransitionProtection(ShrinkProtectionTime);

                transform.localScale = Vector3.Lerp(transform.localScale, targetScale, Time.deltaTime * speed);

                // Sync Detection Field Size
                if (roomVolumeCheck != null && Mathf.Abs(originalScale.x) > 0.0001f)
                {
                    roomVolumeCheck.currentSize = originalDetectionSize * (transform.localScale.x / originalScale.x);
                }

                isShrunk = true;
            }
        }

        private void ResetScale(float speed)
        {
            if (Vector3.Distance(transform.localScale, originalScale) > 0.001f)
            {
                // Protect item from collision damage while colliders expand back out of cart
                GrantTransitionProtection(ExpandProtectionTime);

                transform.localScale = Vector3.Lerp(transform.localScale, originalScale, Time.deltaTime * speed);

                // Sync Detection Field Size
                if (roomVolumeCheck != null && Mathf.Abs(originalScale.x) > 0.0001f)
                {
                    roomVolumeCheck.currentSize = originalDetectionSize * (transform.localScale.x / originalScale.x);
                }
            }
            else
            {
                // Short grace window on the snap frame so final collider settle cannot shatter loot
                GrantTransitionProtection(ExpandProtectionTime);

                transform.localScale = originalScale;
                if (roomVolumeCheck != null) roomVolumeCheck.currentSize = originalDetectionSize;
                isShrunk = false;
            }
        }

        private void ApplyWeightReduction(float factor)
        {
            if (rb == null || pObj == null) return;

            float safeFactor = Mathf.Max(0.05f, factor);
            float baseMass = (pObj.massOriginal > 0f) ? pObj.massOriginal : rb.mass;
            float targetMass = Mathf.Min(baseMass, Mathf.Max(MinReducedMass, baseMass * safeFactor));

            // Use R.E.P.O.'s native override APIs so we cooperate with drones, rotation, and auto-reset cleanly
            pObj.OverrideMass(targetMass, 0.15f);

            // Only apply heavy anti-bounce damping while NOT grabbed so lifting items out of a cart feels effortless
            if (!pObj.grabbed)
            {
                float extraDamping = (1.0f / safeFactor) * 5.0f;
                pObj.OverrideDrag(originalDrag + extraDamping, 0.08f);
                pObj.OverrideAngularDrag(originalAngularDrag + extraDamping, 0.08f);
            }

            if (!materialsModified)
            {
                PhysicsMaterial zeroBounce = GetZeroBounceMaterial();
                foreach (var kvp in originalMaterials)
                {
                    if (kvp.Key != null)
                    {
                        kvp.Key.sharedMaterial = zeroBounce;
                    }
                }
                materialsModified = true;
            }
        }

        private void FixedUpdate()
        {
            // EXTRA DAMPENING: Host-only velocity clamp relative to the cart's velocity so sprinting
            // with a cart never drags shrunk items out the back, while still killing scripted super-bounces.
            if (isShrunk && IsPhysicsAuthority() && rb != null && !rb.isKinematic && pObj != null && !pObj.grabbed)
            {
                Vector3 cartVel = Vector3.zero;
                if (currentCart != null)
                {
                    cartVel = Traverse.Create(currentCart).Field<Vector3>("actualVelocity").Value;
                }

                Vector3 relVel = rb.linearVelocity - cartVel;
                if (relVel.magnitude > MaxRelativeLinearVelocity)
                {
                    rb.linearVelocity = cartVel + Vector3.ClampMagnitude(relVel, MaxRelativeLinearVelocity);
                }

                if (rb.angularVelocity.magnitude > MaxAngularVelocity)
                {
                    rb.angularVelocity = Vector3.ClampMagnitude(rb.angularVelocity, MaxAngularVelocity);
                }
            }
        }

        private void RestoreOriginalMaterials()
        {
            if (!materialsModified) return;

            foreach (var kvp in originalMaterials)
            {
                if (kvp.Key != null)
                {
                    kvp.Key.sharedMaterial = kvp.Value;
                }
            }
            materialsModified = false;
        }
    }

    [HarmonyPatch(typeof(PhysGrabObject), "Start")]
    public static class CartShrink_Patch
    {
        static void Postfix(PhysGrabObject __instance)
        {
            bool isLoot = __instance.GetComponent<ValuableObject>() != null ||
                          __instance.GetComponent<ValuableDiscoverCustom>() != null;

            if (!isLoot) return;

            if (__instance.gameObject.GetComponent<CartShrinkComponent>() == null)
            {
                __instance.gameObject.AddComponent<CartShrinkComponent>();
            }
        }
    }
}
