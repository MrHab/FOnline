using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.World
{
    /// <summary>Bounded runtime batching of fixed authored Stvor decoration.</summary>
    public sealed class RoaCityRenderBatches : MonoBehaviour
    {
        public int BatchedRenderers { get; private set; }
        public int BatchCount { get; private set; }
        public int FailedBatches { get; private set; }
        public bool Ready { get; private set; }
        public int Candidates { get; private set; }
        public int EligibleRenderers { get; private set; }
        public int MeshDetailGroups { get; private set; }
        const int VertexLimit = 32768, TotalVertexLimit = 350000, RendererLimit = 48;
        private static readonly Dictionary<MeshRenderer, Mesh> CutawaySources = new Dictionary<MeshRenderer, Mesh>();
        private readonly List<MeshRenderer> _batched = new List<MeshRenderer>();

        public static bool TryGetCutawaySource(MeshRenderer renderer, out Mesh source)
            => CutawaySources.TryGetValue(renderer, out source);

        private void OnDestroy()
        {
            foreach (var renderer in _batched) CutawaySources.Remove(renderer);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            SceneManager.sceneLoaded -= Loaded;
            SceneManager.sceneLoaded += Loaded;
            for (int i = 0; i < SceneManager.sceneCount; i++) Loaded(SceneManager.GetSceneAt(i), LoadSceneMode.Additive);
        }

        static void Loaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name != "sluiceCity") return;
            foreach (GameObject root in scene.GetRootGameObjects())
                if (root.GetComponent<RoaCityRenderBatches>() != null) return;
            var host = new GameObject("Fixed city render batches");
            SceneManager.MoveGameObjectToScene(host, scene);
            host.AddComponent<RoaCityRenderBatches>();
        }

        static bool FixedRoot(string name) => name == "CityLayout" || name == "StvorCityDressing"
            || name == "StvorWarehouseParking" || name == "StvorInfrastructure";

        public static IEnumerable<Transform> FixedRoots(Scene scene)
        {
            foreach (GameObject sceneRoot in scene.GetRootGameObjects())
            {
                if (sceneRoot == null) continue;
                foreach (Transform node in sceneRoot.GetComponentsInChildren<Transform>(true))
                {
                    if (node == null || !FixedRoot(node.name)) continue;
                    bool covered = false;
                    for (Transform parent = node.parent; parent != null; parent = parent.parent)
                        if (FixedRoot(parent.name)) { covered = true; break; }
                    if (!covered) yield return node;
                }
            }
        }

        public static bool Eligible(MeshRenderer renderer)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy
                || renderer.isPartOfStaticBatch || renderer.HasPropertyBlock()
                || renderer.GetComponentInParent<RoaAuthoredWalkFloor>() != null
                || renderer.GetComponentInParent<Animator>() != null
                || renderer.GetComponentInParent<Animation>() != null
                || renderer.GetComponentInParent<Rigidbody>() != null
                || renderer.GetComponentInParent<LODGroup>() != null
                || renderer.GetComponent<TMPro.TMP_Text>() != null || renderer.GetComponent<TextMesh>() != null) return false;
            MeshFilter filter = renderer.GetComponent<MeshFilter>();
            if (filter == null) return false;
            Mesh mesh = filter.sharedMesh;
            if (mesh == null || !mesh.isReadable || mesh.subMeshCount != 1 || mesh.vertexCount > VertexLimit) return false;
            Material[] materials = renderer.sharedMaterials;
            if (materials.Length != 1 || materials[0] == null || materials[0].renderQueue > 2500) return false;
            for (Transform node = renderer.transform; node != null; node = node.parent)
            {
                string n = node.name.ToLowerInvariant();
                if (n.Contains("gate") || n.Contains("door") || n.Contains("plot") || n.Contains("npc")
                    || n.Contains("wire") || n.Contains("cable")) return false;
            }
            return true;
        }

        IEnumerator Start()
        {
            var propShadows=gameObject.AddComponent<RoaCityPropShadows>();
            // Let authored placement finish before capturing final transforms.
            yield return null;
            yield return RoaCityMeshDetail.Install(gameObject.scene, count => MeshDetailGroups=count);
            int totalVertices = 0;
            foreach (Transform fixedRoot in FixedRoots(gameObject.scene))
            {
                if (fixedRoot == null) continue;
                GameObject root = fixedRoot.gameObject;
                var groups = new Dictionary<(int, int, Material), List<MeshRenderer>>();
                foreach (MeshRenderer renderer in root.GetComponentsInChildren<MeshRenderer>())
                {
                    Candidates++;
                    propShadows.Register(renderer);
                    if (Candidates % 32 == 0) yield return null;
                    if (!Eligible(renderer)) continue;
                    EligibleRenderers++;
                    Vector3 p = renderer.bounds.center;
                    var key = (Mathf.FloorToInt(p.x / 16), Mathf.FloorToInt(p.z / 16), renderer.sharedMaterial);
                    if (!groups.TryGetValue(key, out var group)) groups.Add(key, group = new List<MeshRenderer>());
                    group.Add(renderer);
                }
                foreach (var group in groups.Values)
                {
                    int offset = 0;
                    while (offset < group.Count)
                    {
                        var objects = new List<GameObject>();
                        var sources = new List<(MeshRenderer renderer, Mesh source)>();
                        int vertices = 0;
                        while (offset < group.Count && objects.Count < RendererLimit)
                        {
                            MeshRenderer renderer = group[offset];
                            if (!Eligible(renderer)) { offset++; continue; }
                            Mesh source = renderer.GetComponent<MeshFilter>().sharedMesh;
                            int count = source.vertexCount;
                            if (vertices + count > VertexLimit) break;
                            offset++; vertices += count; objects.Add(renderer.gameObject);
                            sources.Add((renderer, source));
                        }
                        if (objects.Count < 2) continue;
                        if (root == null) { Ready = true; yield break; }
                        if (totalVertices + vertices > TotalVertexLimit) { Ready = true; yield break; }
                        // Unity retains individual renderer visibility, materials,
                        // property blocks and colliders. Transforms must stay fixed.
                        try
                        {
                            StaticBatchingUtility.Combine(objects.ToArray(), root);
                            foreach (var part in sources)
                            {
                                if (!part.renderer.isPartOfStaticBatch) continue;
                                CutawaySources[part.renderer] = part.source;
                                _batched.Add(part.renderer);
                            }
                            BatchedRenderers += objects.Count; BatchCount++; totalVertices += vertices;
                        }
                        catch (System.Exception e) { FailedBatches++; Debug.LogWarning("[ROA] City batch skipped: " + e.Message); }
                        yield return null;
                    }
                }
            }
            Ready = true;
        }
    }
}
