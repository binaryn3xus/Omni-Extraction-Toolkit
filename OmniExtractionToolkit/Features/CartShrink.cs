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

        private PhysGrabObject pObj;
        private RoomVolumeCheck roomVolumeCheck;
        private Vector3 originalScale;
        private Vector3 originalDetectionSize;
        private bool isShrunk = false;
        private bool massModified = false;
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

            if (rb != null)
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

        private void Update()
        {
            if (pObj == null || pObj.dead) return;

            GetSyncedShrinkSettings(out bool shrinkEnabled, out float shrinkFactor, out float shrinkSpeed, out float fieldScale);
            bool isAuthority = IsPhysicsAuthority();

            // 1. Periodically update list of carts on the map
            if (Time.time - lastCartScan > 3f)
            {
                activeCarts.Clear();
                activeCarts.AddRange(FindObjectsByType<PhysGrabCart>(FindObjectsSortMode.None));
                lastCartScan = Time.time;
            }

            // 2. Check if we are inside any cart's storage area (using Host's synced fieldScale)
            bool inAnyCart = false;
            if (shrinkEnabled || (isAuthority && OmniExtractionToolkitPlugin.EnableWeightReduction.Value) || isShrunk || massModified)
            {
                foreach (var cart in activeCarts)
                {
                    if (cart == null || cart.gameObject == null) continue;

                    Transform storageArea = Traverse.Create(cart).Field<Transform>("inCart").Value;
                    if (storageArea == null) continue;

                    if (Vector3.Distance(transform.position, storageArea.position) > 6f) continue;

                    Vector3 localPos = storageArea.InverseTransformPoint(transform.position);
                    if (Mathf.Abs(localPos.x) <= 1.2f * fieldScale && Mathf.Abs(localPos.z) <= 1.5f * fieldScale && localPos.y >= -0.5f * fieldScale && localPos.y <= 5f * fieldScale)
                    {
                        inAnyCart = true;
                        break;
                    }
                }
            }

            // 3. Apply/Reset Visual Shrink (Synced on Host and Clients)
            if (shrinkEnabled && inAnyCart)
            {
                ApplyShrink(shrinkFactor, shrinkSpeed);
            }
            else if (isShrunk)
            {
                ResetScale(shrinkSpeed);
            }

            // 4. Apply/Reset Weight Reduction (Host / Singleplayer Physics Authority Only)
            if (isAuthority)
            {
                if (OmniExtractionToolkitPlugin.EnableWeightReduction.Value && inAnyCart)
                {
                    ApplyWeightReduction(shrinkFactor);
                }
                else if (massModified)
                {
                    ResetMass();
                }
            }
        }

        private void ApplyShrink(float factor, float speed)
        {
            Vector3 targetScale = originalScale * factor;

            if (Vector3.Distance(transform.localScale, targetScale) > 0.001f)
            {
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
                transform.localScale = Vector3.Lerp(transform.localScale, originalScale, Time.deltaTime * speed);

                // Sync Detection Field Size
                if (roomVolumeCheck != null && Mathf.Abs(originalScale.x) > 0.0001f)
                {
                    roomVolumeCheck.currentSize = originalDetectionSize * (transform.localScale.x / originalScale.x);
                }
            }
            else
            {
                transform.localScale = originalScale;
                if (roomVolumeCheck != null) roomVolumeCheck.currentSize = originalDetectionSize;
                isShrunk = false;
            }
        }

        private void ApplyWeightReduction(float factor)
        {
            if (rb != null)
            {
                // LINKED: Weight uses the same factor as shrinking
                float safeFactor = Mathf.Max(0.05f, factor);
                float targetMass = pObj.massOriginal * safeFactor;
                if (Mathf.Abs(rb.mass - targetMass) > 0.01f)
                {
                    rb.mass = targetMass;

                    // COUNTER-BOUNCE: Increase damping significantly to compensate for lower mass and smaller size.
                    rb.linearDamping = originalDrag + (1.0f / safeFactor) * 5.0f;
                    rb.angularDamping = originalAngularDrag + (1.0f / safeFactor) * 5.0f;

                    // Swap to shared zero-bounce material (avoids allocating per-collider clones)
                    PhysicsMaterial zeroBounce = GetZeroBounceMaterial();
                    foreach (var kvp in originalMaterials)
                    {
                        if (kvp.Key != null)
                        {
                            kvp.Key.sharedMaterial = zeroBounce;
                        }
                    }

                    massModified = true;
                }
            }
        }

        private void FixedUpdate()
        {
            // EXTRA DAMPENING: Host-only velocity clamp for shrunk items to prevent "super-bounces"
            // caused by scripts that add fixed impulse forces (like the square basketball).
            if (isShrunk && IsPhysicsAuthority() && rb != null && pObj != null && !pObj.grabbed)
            {
                float maxVel = 1.5f;
                if (rb.linearVelocity.magnitude > maxVel)
                {
                    rb.linearVelocity = Vector3.ClampMagnitude(rb.linearVelocity, maxVel);
                }
            }
        }

        private void ResetMass()
        {
            if (rb != null)
            {
                rb.mass = pObj.massOriginal;
                rb.linearDamping = originalDrag;
                rb.angularDamping = originalAngularDrag;

                // Restore each collider's exact original sharedMaterial
                foreach (var kvp in originalMaterials)
                {
                    if (kvp.Key != null)
                    {
                        kvp.Key.sharedMaterial = kvp.Value;
                    }
                }

                massModified = false;
            }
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
