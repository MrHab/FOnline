using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static class RoaSavedClearanceFootprintProbe
    {
        public static void Run()
        {
            try
            {
                string input = Environment.GetEnvironmentVariable("ROA_SAVED_CLEARANCE_REQUEST");
                string output = Environment.GetEnvironmentVariable("ROA_SAVED_CLEARANCE_OUT");
                if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(output) || Path.GetFullPath(input) == Path.GetFullPath(output))
                    throw new InvalidOperationException("Explicit saved clearance request and external output are required");
                string requestHash = RoaSectorGroundLatticeExport.Digest(input);
                var request = JObject.Parse(File.ReadAllText(input));
                if (request.Value<string>("schema") != "roa.savedClearanceFootprintRequest.v1")
                    throw new InvalidOperationException("Unknown saved clearance request");
                var profiles = new List<object>();
                var files = new Dictionary<string, object>(StringComparer.Ordinal);
                var runtime = new RoaRuntimeSectorCatalog();
                var relief = Resources.Load<RoaGlobalMapRelief>(RoaGlobalMapRelief.ResourceKey);
                foreach (var selection in ((JArray)request["zones"]).OfType<JObject>())
                {
                    string locationId = selection.Value<string>("locationId");
                    string scenePath = KromkaLocationSceneCatalog.ScenePath(locationId);
                    string sceneSha = RoaSectorGroundLatticeExport.Digest(scenePath);
                    if (sceneSha != selection.Value<string>("sceneSHA256"))
                        throw new InvalidOperationException("Saved clearance source scene changed " + locationId);
                    EditorSceneManager.OpenScene(scenePath);
                    var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                    if (location == null || location.LocationId != locationId)
                        throw new InvalidOperationException("Saved clearance location identity differs " + locationId);
                    var requested = ((JArray)selection["objectIds"]).Values<string>().ToArray();
                    if (requested.Length == 0 || requested.Distinct(StringComparer.Ordinal).Count() != requested.Length)
                        throw new InvalidOperationException("Missing or duplicate saved clearance object IDs " + locationId);
                    var markers = location.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
                    var objects = requested.Select(id => Capture(markers.Single(marker => marker.StableObjectId == id), files)).ToArray();
                    var previews = new List<object>();
                    if (selection["proposedPoses"] is JArray proposals && proposals.Count > 0)
                    {
                        var profile = runtime.Find(locationId);
                        if (profile == null || profile.zoneId != selection.Value<string>("zoneId"))
                            throw new InvalidOperationException("Mismatched runtime support profile " + locationId);
                        var ground = SavedGround(location.GroundRenderer, files);
                        var seen = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var proposal in proposals.OfType<JObject>())
                        {
                            string id = proposal.Value<string>("id");
                            if (!requested.Contains(id) || !seen.Add(id))
                                throw new InvalidOperationException("Invalid proposed clearance marker " + id);
                            var marker = markers.Single(candidate => candidate.StableObjectId == id);
                            try { previews.Add(Preview(marker, proposal, profile, relief, ground, files)); }
                            catch (InvalidOperationException error) { previews.Add(new { id, rejected = error.Message }); }
                            catch (TargetInvocationException error) { previews.Add(new { id, rejected = error.InnerException?.Message ?? error.Message }); }
                        }
                    }
                    if (RoaSectorGroundLatticeExport.Digest(scenePath) != sceneSha)
                        throw new InvalidOperationException("Saved clearance scene changed during read " + locationId);
                    profiles.Add(new { zoneId = selection.Value<string>("zoneId"), locationId, scenePath, sceneSHA256 = sceneSha, objects, previews });
                }
                if (RoaSectorGroundLatticeExport.Digest(input) != requestHash)
                    throw new InvalidOperationException("Saved clearance request changed during read");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
                File.WriteAllText(output, JsonConvert.SerializeObject(new
                {
                    schema = "roa.savedClearanceFootprints.v1", requestSHA256 = requestHash,
                    editorVersion = Application.unityVersion, profiles, sourceAssets = files
                }, Formatting.None));
                Debug.Log("Saved clearance measured in " + profiles.Count + " scenes without modifications");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }

        static RoaMeshSurfaceHeight SavedGround(Renderer renderer, Dictionary<string, object> files)
        {
            var surface = renderer.GetComponent<RoaSectorSurface>();
            var field = typeof(RoaSectorSurface).GetField("_surfaceCollider", BindingFlags.NonPublic | BindingFlags.Instance);
            var collider = surface == null ? null : field?.GetValue(surface) as MeshCollider;
            if (collider == null || collider.gameObject != renderer.gameObject || !collider.enabled || collider.isTrigger || collider.convex)
                throw new InvalidOperationException("Saved authored native ground collider missing " + renderer.name);
            var mesh = collider.sharedMesh;
            Bind(mesh, files);
            return new RoaMeshSurfaceHeight(RoaDryRoadNativePhysicalCapture.Positions(mesh).Select(collider.transform.TransformPoint).ToArray(),
                RoaDryRoadNativePhysicalCapture.NativeCollisionIndices(mesh));
        }

        static object Preview(KromkaPlacedObjectAuthoring marker, JObject proposal, RoaSectorSurface.Profile profile,
            RoaGlobalMapRelief relief, RoaMeshSurfaceHeight ground, Dictionary<string, object> files)
        {
            if (!marker.gameObject.activeInHierarchy || !new[] { "cover", "scenery" }.Contains(marker.Role)
                || !marker.GameplayTags.Any(tag => tag == "zone-kit" || tag == "scatter")
                || marker.GameplayTags.Any(tag => tag == "resource" || tag == "interactive" || tag == "quest" || tag == "container" || tag == "storage"))
                throw new InvalidOperationException("Protected clearance object cannot use optional seating preview " + marker.StableObjectId);
            float x = proposal.Value<float>("x"), z = proposal.Value<float>("z"), sourceY = proposal.Value<float>("sourceY");
            if (!float.IsFinite(x) || !float.IsFinite(z) || !float.IsFinite(sourceY) || !ground.TryHeight(x, z, out float physicalY))
                throw new InvalidOperationException("No saved ground beneath proposed clearance position " + marker.StableObjectId);
            var original = marker.transform.position;
            var projection = marker.GetComponent<RoaTerrainPlacement>();
            if (projection == null || Mathf.Abs(original.y - projection.GroundOffset - sourceY) > .001f)
                throw new InvalidOperationException("Clearance source height differs from saved authoring " + marker.StableObjectId);
            float projected = RoaSectorSurface.Height(profile, relief, x, z, true);
            try
            {
                marker.transform.position = new Vector3(x, sourceY + projected, z);
                if (marker.ServerArchetypeId == "dryBush" && marker.GameplayTags.Contains("scatter"))
                {
                    var seat = typeof(RoaSectorSurface).GetMethod("SeatNativeBushStems", BindingFlags.NonPublic | BindingFlags.Static);
                    if (seat == null) throw new InvalidOperationException("Saved bush seating producer unavailable");
                    projected += (float)seat.Invoke(null, new object[] { marker, ground });
                }
                return new { id = marker.StableObjectId, savedGroundY = physicalY, sourceY, groundOffset = projected,
                    objectAtProposedPose = Capture(marker, files) };
            }
            finally { marker.transform.position = original; }
        }

        static object Capture(KromkaPlacedObjectAuthoring marker, Dictionary<string, object> files)
        {
            var renderers = new List<object>();
            var colliders = new List<object>();
            foreach (var renderer in marker.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy || renderer.forceRenderingOff) continue;
                Mesh mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) throw new InvalidOperationException("Active renderer without saved mesh " + renderer.name);
                string meshPath = Bind(mesh, files);
                var materials = renderer.sharedMaterials.Select(material => new
                {
                    path = Bind(material, files), name = material?.name, shader = material?.shader?.name,
                    queue = material?.renderQueue, renderType = material?.GetTag("RenderType", false, ""),
                    alphaClip = material != null && material.HasProperty("_AlphaClip") && material.GetFloat("_AlphaClip") >= .5f,
                    alphaTest = material != null && material.IsKeywordEnabled("_ALPHATEST_ON")
                }).ToArray();
                renderers.Add(new
                {
                    name = renderer.name, meshPath, meshName = mesh.name, materials,
                    subMeshIndexCounts = Enumerable.Range(0, mesh.subMeshCount).Select(part => mesh.GetIndexCount(part)).ToArray(),
                    vertices = RoaDryRoadNativePhysicalCapture.Positions(mesh).Select(renderer.transform.TransformPoint).Select(Coordinates).ToArray(),
                    indices = RoaDryRoadNativePhysicalCapture.NativeCollisionIndices(mesh)
                });
            }
            foreach (var collider in marker.GetComponentsInChildren<Collider>(true))
            {
                if (!collider.enabled || collider.isTrigger || !collider.gameObject.activeInHierarchy) continue;
                if (collider is BoxCollider box)
                {
                    var corners = Enumerable.Range(0, 8).Select(i => box.center + Vector3.Scale(box.size, new Vector3(
                        (i & 1) == 0 ? -.5f : .5f, (i & 2) == 0 ? -.5f : .5f, (i & 4) == 0 ? -.5f : .5f)));
                    colliders.Add(new { kind = "box", corners = corners.Select(box.transform.TransformPoint).Select(Coordinates).ToArray() });
                }
                else
                {
                    colliders.Add(new { kind = collider.GetType().Name, minimum = Coordinates(collider.bounds.min), maximum = Coordinates(collider.bounds.max) });
                }
            }
            return new
            {
                id = marker.StableObjectId, model = marker.ServerArchetypeId, active = marker.gameObject.activeInHierarchy,
                position = Coordinates(marker.transform.position), scale = Coordinates(marker.transform.lossyScale),
                rotation = new[] { marker.transform.rotation.x, marker.transform.rotation.y, marker.transform.rotation.z, marker.transform.rotation.w },
                prefabPath = Bind(PrefabUtility.GetCorrespondingObjectFromSource(marker.gameObject), files), renderers, colliders
            };
        }

        static string Bind(Object asset, Dictionary<string, object> files)
        {
            string path = asset == null ? null : AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path) || files.ContainsKey(path)) return path;
            files.Add(path, new
            {
                assetDatabaseHash = AssetDatabase.GetAssetDependencyHash(path).ToString(),
                sha256 = File.Exists(path) ? RoaSectorGroundLatticeExport.Digest(path) : null,
                metaSHA256 = File.Exists(path + ".meta") ? RoaSectorGroundLatticeExport.Digest(path + ".meta") : null
            });
            return path;
        }

        static float[] Coordinates(Vector3 point) => new[] { point.x, point.y, point.z };
    }
}
