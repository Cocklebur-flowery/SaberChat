using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.XR;
using Object = UnityEngine.Object;

namespace SaberChat
{
    internal sealed class RoomSpaceClient
    {
        private const float ReadyInterval = 1f;
        private const float ResyncCooldown = 0.25f;
        private const float InteractCooldown = 0.2f;
        private const float MaxInteractRange = 3.3f;
        private const float MaxLabelDistanceSq = 144f;

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static bool materialLogged;

        private readonly GameObject root;
        private readonly List<EntityView> entities = new List<EntityView>(SpaceProtocol.MaxEntities);
        private readonly List<uint> seenIds = new List<uint>(SpaceProtocol.MaxEntities);
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private Material entityMaterial;
        private bool materialReady;
        private float materialAlpha = 1f;

        private uint membership;
        private uint revision;
        private bool hasSpawn;
        private Vector3 spawn;
        private float nextReady;
        private float nextResync;
        private float nextInteract;
        private uint interactRequest;
        private uint hoveredId;
        private bool visible;

        private Transform leftHand, rightHand;
        private int controllerScene = -1;
        private float nextControllerScan;
        private bool leftGripReady, rightGripReady;

        internal RoomSpaceClient(Transform parent)
        {
            root = new GameObject("SaberChat Space");
            root.transform.SetParent(parent, false);
            root.SetActive(false);
        }

        internal Vector3 PlayerOffset(byte remoteSlot, byte localSlot)
        {
            var origin = hasSpawn ? spawn : new Vector3(SpaceProtocol.SpawnX(localSlot), 0f, 0f);
            return new Vector3(SpaceProtocol.SpawnX(remoteSlot), 0f, 0f) - origin;
        }

        internal void OnSceneChanged()
        {
            leftGripReady = rightGripReady = false;
            leftHand = rightHand = null;
            controllerScene = -1;
            nextControllerScan = 0;
            SetHover(0);
            SetVisible(InMenu() && membership != 0);
        }

        internal void SetHidden()
        {
            leftGripReady = rightGripReady = false;
            SetHover(0);
            SetVisible(false);
        }

        internal void Clear()
        {
            for (int i = 0; i < entities.Count; i++)
                entities[i].Dispose();
            entities.Clear();
            membership = 0;
            revision = 0;
            hasSpawn = false;
            spawn = Vector3.zero;
            nextReady = 0;
            nextResync = 0;
            nextInteract = 0;
            interactRequest = 0;
            hoveredId = 0;
            leftGripReady = rightGripReady = false;
            SetVisible(false);
        }

        internal void Dispose()
        {
            Clear();
            if (entityMaterial) Object.Destroy(entityMaterial);
            entityMaterial = null;
            materialReady = false;
            if (root) Object.Destroy(root);
        }

        internal void Tick(float now, byte slot, uint currentMembership, bool blocked, Action<byte[]> send)
        {
            if (slot == 0 || currentMembership == 0)
            {
                if (membership != 0 || entities.Count > 0) Clear();
                else SetHidden();
                return;
            }
            if (membership != currentMembership)
                ResetForMembership(slot, currentMembership);

            if (now >= nextReady)
            {
                nextReady = now + ReadyInterval;
                send(SpaceProtocol.ReadyPacket(membership, revision));
            }

            bool inMenu = InMenu();
            SetVisible(inMenu);
            if (!inMenu || blocked || revision == 0 || entities.Count == 0)
            {
                leftGripReady = rightGripReady = false;
                SetHover(0);
                return;
            }

            EnsureControllers(now);
            uint bestId = 0;
            float bestDist = float.MaxValue;
            uint clickedId = 0;

            EvaluateHand(XRNode.LeftHand, leftHand, ref leftGripReady, ref bestId, ref bestDist, ref clickedId);
            EvaluateHand(XRNode.RightHand, rightHand, ref rightGripReady, ref bestId, ref bestDist, ref clickedId);

            SetHover(bestId);
            if (clickedId != 0 && now >= nextInteract)
            {
                nextInteract = now + InteractCooldown;
                if (++interactRequest == 0) interactRequest = 1;
                send(SpaceProtocol.InteractPacket(membership, interactRequest, clickedId));
            }
        }

        internal void Receive(byte[] data, float now, byte slot, uint currentMembership, Action<byte[]> send)
        {
            if (slot == 0 || currentMembership == 0) return;
            if (SpaceProtocol.Membership(data) != currentMembership) return;
            if (membership != currentMembership)
                ResetForMembership(slot, currentMembership);

            if (data[3] == SpaceProtocol.Snapshot)
            {
                uint snapRev = SpaceProtocol.SnapshotRevision(data);
                if (revision != 0 && unchecked((int)(snapRev - revision)) <= 0) return;
                ApplySnapshot(data, snapRev);
                nextReady = now + ReadyInterval;
                send(SpaceProtocol.ReadyPacket(membership, revision));
                return;
            }

            if (data[3] == SpaceProtocol.Delta)
            {
                uint from = SpaceProtocol.DeltaFromRevision(data);
                uint to = SpaceProtocol.DeltaToRevision(data);
                if (revision == 0)
                {
                    RequestResync(now, send, 0);
                    return;
                }
                if (unchecked((int)(to - revision)) <= 0) return;
                if (from != revision)
                {
                    RequestResync(now, send, revision);
                    return;
                }
                if (!TryApplyDelta(data, to))
                {
                    RequestResync(now, send, 0);
                    return;
                }
                nextReady = now + ReadyInterval;
                send(SpaceProtocol.ReadyPacket(membership, revision));
            }
        }

        internal void Render(Camera camera)
        {
            if (!visible || !camera || entities.Count == 0) return;
            var camPos = camera.transform.position;
            for (int i = 0; i < entities.Count; i++)
                entities[i].UpdateLabel(camera.transform, camPos, MaxLabelDistanceSq);
        }

        private void ResetForMembership(byte slot, uint newMembership)
        {
            Clear();
            membership = newMembership;
            spawn = new Vector3(SpaceProtocol.SpawnX(slot), 0f, 0f);
        }

        private void RequestResync(float now, Action<byte[]> send, uint reportRevision)
        {
            if (now < nextResync) return;
            nextResync = now + ResyncCooldown;
            nextReady = now + ReadyInterval;
            send(SpaceProtocol.ReadyPacket(membership, reportRevision));
        }

        private void ApplySnapshot(byte[] data, uint snapRev)
        {
            hasSpawn = true;
            spawn = new Vector3(
                SpaceProtocol.SnapshotSpawnX(data),
                SpaceProtocol.SnapshotSpawnY(data),
                SpaceProtocol.SnapshotSpawnZ(data));
            revision = snapRev;

            var incoming = SpaceProtocol.ReadSnapshotEntities(data);
            seenIds.Clear();
            for (int i = 0; i < incoming.Length; i++)
            {
                seenIds.Add(incoming[i].Id);
                UpsertEntity(incoming[i]);
            }
            for (int i = entities.Count - 1; i >= 0; i--)
            {
                if (seenIds.Contains(entities[i].Id)) continue;
                if (hoveredId == entities[i].Id) hoveredId = 0;
                entities[i].Dispose();
                entities.RemoveAt(i);
            }
            SetVisible(InMenu());
        }

        private bool TryApplyDelta(byte[] data, uint toRevision)
        {
            byte op = SpaceProtocol.DeltaOp(data);
            if (op == SpaceProtocol.OpUpsert)
            {
                var incoming = SpaceProtocol.ReadDeltaEntity(data);
                if (FindEntity(incoming.Id) == null && entities.Count >= SpaceProtocol.MaxEntities)
                    return false;
                UpsertEntity(incoming);
            }
            else if (op == SpaceProtocol.OpRemove)
            {
                uint id = SpaceProtocol.DeltaRemovedId(data);
                RemoveEntity(id);
            }
            revision = toRevision;
            return true;
        }

        private void UpsertEntity(SpaceProtocol.EntityData data)
        {
            var view = FindEntity(data.Id);
            if (view == null)
            {
                view = new EntityView(root.transform, data.Id, data.Shape, ResolveMaterial);
                entities.Add(view);
            }
            view.Apply(data, spawn, properties, materialAlpha, hoveredId == data.Id);
            if (!data.Interactable && hoveredId == data.Id) SetHover(0);
        }

        private void RemoveEntity(uint id)
        {
            for (int i = 0; i < entities.Count; i++)
            {
                if (entities[i].Id != id) continue;
                if (hoveredId == id) hoveredId = 0;
                entities[i].Dispose();
                entities.RemoveAt(i);
                return;
            }
        }

        private EntityView FindEntity(uint id)
        {
            for (int i = 0; i < entities.Count; i++)
                if (entities[i].Id == id) return entities[i];
            return null;
        }

        private void SetHover(uint newHover)
        {
            if (hoveredId == newHover) return;
            if (hoveredId != 0) FindEntity(hoveredId)?.SetHighlighted(false, properties, materialAlpha);
            hoveredId = newHover;
            if (hoveredId != 0) FindEntity(hoveredId)?.SetHighlighted(true, properties, materialAlpha);
        }

        private void SetVisible(bool show)
        {
            if (visible == show) return;
            visible = show;
            if (root) root.SetActive(show);
        }

        private static bool InMenu() =>
            SceneManager.GetActiveScene().name == "MainMenu" &&
            !SceneManager.GetSceneByName("GameCore").isLoaded;

        private void EnsureControllers(float now)
        {
            int handle = SceneManager.GetActiveScene().handle;
            bool needScan = controllerScene != handle ||
                ((!leftHand || !leftHand.gameObject.activeInHierarchy ||
                  !rightHand || !rightHand.gameObject.activeInHierarchy) && now >= nextControllerScan);
            if (!needScan) return;

            controllerScene = handle;
            nextControllerScan = now + 0.5f;
            leftHand = rightHand = null;
            var controllers = Object.FindObjectsOfType<VRController>();
            for (int i = 0; i < controllers.Length; i++)
            {
                var c = controllers[i];
                if (!c || !c.isActiveAndEnabled) continue;
                if (c.node == XRNode.LeftHand) leftHand = c.transform;
                else if (c.node == XRNode.RightHand) rightHand = c.transform;
            }
        }

        private void EvaluateHand(XRNode node, Transform hand, ref bool gripReady,
            ref uint bestId, ref float bestDist, ref uint clickedId)
        {
            var device = InputDevices.GetDeviceAtXRNode(node);
            if (!hand || !hand.gameObject.activeInHierarchy || !device.isValid ||
                !device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !device.TryGetFeatureValue(CommonUsages.gripButton, out bool down))
            {
                gripReady = false;
                return;
            }

            bool edge = down && gripReady;
            gripReady = !down;

            var origin = hand.position;
            var dir = hand.forward;
            if (dir.sqrMagnitude < 1e-4f) return;
            dir.Normalize();

            uint handHit = 0;
            float handDist = float.MaxValue;
            for (int i = 0; i < entities.Count; i++)
            {
                var entity = entities[i];
                if (!entity.Data.Interactable) continue;
                if (TryHitEntity(origin, dir, entity, out float dist) && dist < handDist)
                {
                    handDist = dist;
                    handHit = entity.Id;
                }
            }

            if (handHit != 0 && handDist < bestDist)
            {
                bestDist = handDist;
                bestId = handHit;
            }
            if (edge && handHit != 0 && clickedId == 0)
                clickedId = handHit;
        }

        private static bool TryHitEntity(Vector3 rayOrigin, Vector3 rayDir, EntityView entity, out float distance)
        {
            distance = float.MaxValue;
            var data = entity.Data;
            var entityPos = entity.ScenePosition;
            float halfExtent = 0.5f * Mathf.Max(data.ScaleX, Mathf.Max(data.ScaleY, data.ScaleZ));
            float maxReach = MaxInteractRange + halfExtent;
            if ((entityPos - rayOrigin).sqrMagnitude > maxReach * maxReach) return false;

            var invRot = Quaternion.Inverse(entity.SceneRotation);
            var relOrigin = invRot * (rayOrigin - entityPos);
            var relDir = invRot * rayDir;
            var localOrigin = new Vector3(relOrigin.x / data.ScaleX, relOrigin.y / data.ScaleY, relOrigin.z / data.ScaleZ);
            var localDir = new Vector3(relDir.x / data.ScaleX, relDir.y / data.ScaleY, relDir.z / data.ScaleZ);

            float t;
            if (data.Shape == SpaceProtocol.ShapeSphere)
            {
                if (!RayUnitSphere(localOrigin, localDir, out t)) return false;
            }
            else
            {
                if (!RayUnitBox(localOrigin, localDir, out t)) return false;
            }
            if (t < 0f || t > maxReach) return false;
            distance = t;
            return true;
        }

        private static bool RayUnitSphere(Vector3 o, Vector3 d, out float t)
        {
            t = 0f;
            float a = Vector3.Dot(d, d);
            if (a < 1e-8f) return false;
            float b = Vector3.Dot(o, d);
            float c = Vector3.Dot(o, o) - 0.25f;
            float disc = b * b - a * c;
            if (disc < 0f) return false;
            float sqrt = Mathf.Sqrt(disc);
            float t1 = (-b + sqrt) / a;
            if (t1 < 0f) return false;
            float t0 = (-b - sqrt) / a;
            t = t0 >= 0f ? t0 : 0f;
            return true;
        }

        private static bool RayUnitBox(Vector3 o, Vector3 d, out float t)
        {
            float tMin = 0f, tMax = float.MaxValue;
            if (!Slab(o.x, d.x, ref tMin, ref tMax) ||
                !Slab(o.y, d.y, ref tMin, ref tMax) ||
                !Slab(o.z, d.z, ref tMin, ref tMax))
            {
                t = 0f;
                return false;
            }
            t = tMin;
            return true;
        }

        private static bool Slab(float origin, float dir, ref float tMin, ref float tMax)
        {
            if (Mathf.Abs(dir) < 1e-6f)
                return origin >= -0.5f && origin <= 0.5f;
            float inv = 1f / dir;
            float t1 = (-0.5f - origin) * inv;
            float t2 = (0.5f - origin) * inv;
            if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
            if (t1 > tMin) tMin = t1;
            if (t2 < tMax) tMax = t2;
            return tMin <= tMax;
        }

        private Material ResolveMaterial(Material primitiveDefault)
        {
            if (materialReady) return entityMaterial;
            materialReady = true;

            string defaultShader = primitiveDefault && primitiveDefault.shader ? primitiveDefault.shader.name : "(none)";
            var simpleLit = FindShader("Custom/SimpleLit");
            var unlitColor = FindShader("Unlit/Color");
            var internalColored = FindShader("Hidden/Internal-Colored");

            entityMaterial = TryCreateMaterial(simpleLit, true, false)
                ?? TryCreateMaterial(unlitColor, false, false)
                ?? TryCreateMaterial(internalColored, false, true);
            materialAlpha = entityMaterial ? 0f : 1f;

            if (!materialLogged)
            {
                materialLogged = true;
                string selected = entityMaterial && entityMaterial.shader ? entityMaterial.shader.name : "(fallback-default)";
                Debug.Log($"[SaberChat] Entity material: default={defaultShader}, selected={selected}, alpha={materialAlpha}, " +
                    $"probes[SimpleLit={simpleLit != null},UnlitColor={unlitColor != null},InternalColored={internalColored != null}]");
            }
            return entityMaterial;
        }

        private static Shader FindShader(string name)
        {
            var shader = Shader.Find(name);
            if (shader && shader.isSupported) return shader;
            var loaded = Resources.FindObjectsOfTypeAll<Shader>();
            for (int i = 0; i < loaded.Length; i++)
                if (loaded[i] && loaded[i].isSupported && string.Equals(loaded[i].name, name, StringComparison.Ordinal))
                    return loaded[i];
            return null;
        }

        private static Material TryCreateMaterial(Shader shader, bool simpleLit, bool internalColored)
        {
            if (!shader) return null;
            var mat = new Material(shader);
            if (!mat.HasProperty(ColorId))
            {
                Object.Destroy(mat);
                return null;
            }
            mat.renderQueue = 2000;
            if (simpleLit)
            {
                mat.DisableKeyword("_EMISSION");
                mat.DisableKeyword("ENABLE_SPECULAR");
                mat.DisableKeyword("ENABLE_BLOOM_FOG");
                if (mat.HasProperty("_BlendSrcFactor")) mat.SetFloat("_BlendSrcFactor", (float)BlendMode.One);
                if (mat.HasProperty("_BlendDstFactor")) mat.SetFloat("_BlendDstFactor", (float)BlendMode.Zero);
                if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 1f);
                if (mat.HasProperty("_CullMode")) mat.SetFloat("_CullMode", (float)CullMode.Back);
                if (mat.HasProperty("_Glow")) mat.SetFloat("_Glow", 0f);
                if (mat.HasProperty("_Bloom")) mat.SetFloat("_Bloom", 0f);
                if (mat.HasProperty("_WhiteBoost")) mat.SetFloat("_WhiteBoost", 0f);
                if (mat.HasProperty("_Ambient")) mat.SetFloat("_Ambient", 0.65f);
                if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", Color.black);
                if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", Texture2D.whiteTexture);
                if (mat.HasProperty("_Tex")) mat.SetTexture("_Tex", Texture2D.whiteTexture);
            }
            else if (internalColored)
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.One);
                mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                mat.SetInt("_ZWrite", 1);
                mat.SetInt("_ZTest", (int)CompareFunction.LessEqual);
                mat.SetInt("_Cull", (int)CullMode.Back);
            }
            return mat;
        }

        private sealed class EntityView
        {
            internal readonly uint Id;
            internal SpaceProtocol.EntityData Data;
            internal Vector3 ScenePosition;
            internal Quaternion SceneRotation;

            private readonly GameObject root;
            private readonly Func<Material, Material> resolveMaterial;
            private GameObject meshObject;
            private Renderer meshRenderer;
            private readonly TextMeshPro label;
            private byte shape;
            private Color baseColor;
            private Vector3 baseScale;
            private bool highlighted;

            internal EntityView(Transform parent, uint id, byte initialShape,
                Func<Material, Material> resolveMaterial)
            {
                Id = id;
                this.resolveMaterial = resolveMaterial;
                root = new GameObject($"SaberChat Entity {Id}");
                root.transform.SetParent(parent, false);
                label = RemotePlayer.Label(root.transform);
                label.fontSize = 3.2f;
                label.rectTransform.sizeDelta = new Vector2(10f, 1.3f);
                ChineseText.Bind(label);
                BuildMesh(initialShape);
            }

            internal void Apply(SpaceProtocol.EntityData data, Vector3 spawn,
                MaterialPropertyBlock properties, float alpha, bool isHighlighted)
            {
                Data = data;
                if (shape != data.Shape) BuildMesh(data.Shape);

                ScenePosition = new Vector3(data.PosX, data.PosY, data.PosZ) - spawn;
                SceneRotation = new Quaternion(data.RotX, data.RotY, data.RotZ, data.RotW);
                baseScale = new Vector3(data.ScaleX, data.ScaleY, data.ScaleZ);
                baseColor = new Color32(data.R, data.G, data.B, 255);
                highlighted = isHighlighted;

                meshObject.transform.SetPositionAndRotation(ScenePosition, SceneRotation);
                ApplyVisual(properties, alpha);

                if (string.IsNullOrEmpty(data.Label))
                {
                    if (label.gameObject.activeSelf) label.gameObject.SetActive(false);
                }
                else
                {
                    ChineseText.Set(label, data.Label);
                }
            }

            internal void SetHighlighted(bool value, MaterialPropertyBlock properties, float alpha)
            {
                if (highlighted == value) return;
                highlighted = value;
                ApplyVisual(properties, alpha);
            }

            internal void UpdateLabel(Transform cameraTransform, Vector3 cameraPos, float maxDistSq)
            {
                if (string.IsNullOrEmpty(Data.Label))
                {
                    if (label.gameObject.activeSelf) label.gameObject.SetActive(false);
                    return;
                }
                var labelPos = ScenePosition + Vector3.up * (0.5f * Data.ScaleY + 0.18f);
                bool show = (labelPos - cameraPos).sqrMagnitude <= maxDistSq;
                if (show)
                {
                    var forward = RemotePlayer.HorizontalDirection(labelPos - cameraPos, cameraTransform);
                    label.transform.SetPositionAndRotation(labelPos, Quaternion.LookRotation(forward, Vector3.up));
                }
                if (show != label.gameObject.activeSelf) label.gameObject.SetActive(show);
            }

            internal void Dispose()
            {
                if (root) Object.Destroy(root);
            }

            private void BuildMesh(byte newShape)
            {
                if (meshObject) Object.Destroy(meshObject);
                shape = newShape;
                meshObject = GameObject.CreatePrimitive(
                    shape == SpaceProtocol.ShapeSphere ? PrimitiveType.Sphere : PrimitiveType.Cube);
                meshObject.name = shape == SpaceProtocol.ShapeSphere ? "Sphere" : "Cube";
                var collider = meshObject.GetComponent<Collider>();
                if (collider) collider.enabled = false;
                meshObject.transform.SetParent(root.transform, false);
                meshRenderer = meshObject.GetComponent<Renderer>();
                meshRenderer.shadowCastingMode = ShadowCastingMode.Off;
                meshRenderer.receiveShadows = false;
                var shared = resolveMaterial(meshRenderer.sharedMaterial);
                if (shared) meshRenderer.sharedMaterial = shared;
            }

            private void ApplyVisual(MaterialPropertyBlock properties, float alpha)
            {
                meshObject.transform.localScale = highlighted ? baseScale * 1.08f : baseScale;
                var display = highlighted ? Color.Lerp(baseColor, Color.white, 0.28f) : baseColor;
                display.a = alpha;
                properties.SetColor(ColorId, display);
                meshRenderer.SetPropertyBlock(properties);
            }
        }
    }
}
