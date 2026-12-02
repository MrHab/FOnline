using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Globalization;
using Kromka;
using Kromka.Authoring;
using Newtonsoft.Json;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Checks the saved arena with its real colliders and captures desktop/mobile views.</summary>
    public static class RoaClanSiegeArenaProbe
    {
        private const float Step = .5f;
        private const int Side = 157;
        private static bool[] _walkable;
        private static bool[] _right;
        private static bool[] _up;

        [MenuItem("Realm of Ashes/Locations/Check clan siege arena")]
        public static void Run()
        {
            try
            {
                string output = Environment.GetEnvironmentVariable("ROA_SIEGE_OUTPUT");
                if (string.IsNullOrWhiteSpace(output))
                    output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../clan-siege-preview"));
                Directory.CreateDirectory(output);
                EditorSceneManager.OpenScene(KromkaLocationSceneCatalog.ScenePath("clanSiege"));
                var location = Object.FindFirstObjectByType<RoaUnityLocationScene>();
                Require(location != null && location.LocationId == "clanSiege" && location.ReplaceServerStaticGeometry,
                    "saved native scene");
                var authoring = Object.FindFirstObjectByType<KromkaLocationAuthoring>();
                Require(authoring != null, "scene authoring");
                Require(authoring.Validate(out string error), error ?? "scene authoring");
                Require(authoring.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true).Length == 11,
                    "ten stable objects and a terrain marker");
                Require(authoring.GetComponentsInChildren<KromkaSpawnAuthoring>(true)
                    .Count(s => s.Kind == KromkaSpawnKind.ClanAttacker) == 7, "seven attacker lanes");
                Require(authoring.GetComponentsInChildren<KromkaSpawnAuthoring>(true)
                    .Count(s => s.Kind == KromkaSpawnKind.ClanDefender) == 7, "seven defender lanes");
                foreach (Transform native in authoring.GetComponentsInChildren<Transform>(true)
                    .Where(t => t.name.StartsWith("SM_", StringComparison.Ordinal)
                        && t.parent != null && t.parent.name.StartsWith(t.name + "_", StringComparison.Ordinal)))
                {
                    Renderer[] renderers = native.GetComponentsInChildren<Renderer>(true);
                    Require(renderers.Length > 0, "missing native visual " + native.name);
                    Bounds bounds = renderers[0].bounds;
                    foreach (Renderer renderer in renderers.Skip(1)) bounds.Encapsulate(renderer.bounds);
                    Require(bounds.min.x >= -40.01f && bounds.max.x <= 40.01f
                        && bounds.min.z >= -40.01f && bounds.max.z <= 40.01f,
                        "native model leaves 80 m ground: " + native.name + " " + bounds);
                    Require(Mathf.Abs(bounds.min.y) <= .08f,
                        "native model is not grounded: " + native.name + " " + bounds.min.y);
                }
                string fingerprint = Fingerprint(authoring.transform);
                File.WriteAllText(Path.Combine(output, "fingerprint.json"),
                    JsonConvert.SerializeObject(new { arena = "clanSiege", fingerprint }, Formatting.Indented) + "\n");
                if (Environment.GetEnvironmentVariable("ROA_SIEGE_FINGERPRINT_ONLY") == "1")
                {
                    Debug.Log("[SIEGE ARENA PROBE] Saved-scene fingerprint " + fingerprint);
                    if (Application.isBatchMode) EditorApplication.Exit(0);
                    return;
                }
                string repository = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
                string authored = File.ReadAllText(Path.Combine(repository, "data/locations/clanSiege.json"));
                var groundPainter = new GameObject("SiegeGroundPainter").AddComponent<RoaLocalTerrain>();
                groundPainter.InitializeAuthoredSurface(
                    JsonConvert.DeserializeObject<LocationDefinition>(authored), null, location.GroundRenderer);
                Physics.SyncTransforms();
                BuildGrid();
                var objectives = new[] {
                    new Vector2(-17,-13), new Vector2(0,-9), new Vector2(17,-13),
                    new Vector2(0,3), new Vector2(0,19)
                };
                int routes = 0;
                for (int faction = 0; faction < 2; faction++)
                for (int lane = 0; lane < 7; lane++)
                {
                    Vector2 spawn = new Vector2((lane - 3) * 2.2f, faction == 0 ? -30 : 31);
                    Require(Free(spawn), "blocked spawn lane " + faction + "/" + lane);
                    foreach (Vector2 objective in objectives)
                    {
                        List<Vector2> path = Route(spawn, objective);
                        Require(path != null, "unreachable objective " + faction + "/" + lane + "/" + objective);
                        Walk(path, faction + "/" + lane + "/" + objective);
                        routes++;
                    }
                }
                Capture(output, "desktop-attacker", new Vector3(27, 41, -60), new Vector3(0, 0, -1), 1920, 1080);
                Capture(output, "desktop-defender", new Vector3(-36, 40, 57), new Vector3(0, 0, 7), 1920, 1080);
                Capture(output, "mobile-attacker", new Vector3(24, 35, -51), new Vector3(0, 0, -2), 844, 390);
                Capture(output, "mobile-relays", new Vector3(16, 8, -25), new Vector3(0, 1, -11), 844, 390);
                Capture(output, "mobile-gate", new Vector3(15, 8, -13), new Vector3(0, 1, 3), 844, 390);
                Capture(output, "mobile-core", new Vector3(14, 8, 11), new Vector3(0, 1, 19), 844, 390);
                File.WriteAllText(Path.Combine(output, "report.json"),
                    JsonConvert.SerializeObject(new { arena = "clanSiege", lanes = 14, routes,
                        objectives = 5, nativeObjects = 10, privateScene = true, fingerprint }, Formatting.Indented) + "\n");
                Debug.Log("[SIEGE ARENA PROBE] PASS " + routes + " actual capsule routes, 14 spawn lanes, desktop/mobile captures.");
                if (Application.isBatchMode) EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                else throw;
            }
        }

        private static float Coord(int index) => -39f + index * Step;
        private static int Index(float value) => Mathf.RoundToInt((value + 39) / Step);
        private static int Key(int x, int z) => z * Side + x;
        private static bool CapsuleFree(float x, float z)
        {
            Collider[] hits = Physics.OverlapCapsule(new Vector3(x, .5f, z),
                new Vector3(x, 1.3f, z), .48f, ~0, QueryTriggerInteraction.Ignore);
            return hits.All(hit => hit.name == "Ground_EDITABLE");
        }

        private static void BuildGrid()
        {
            _walkable = new bool[Side * Side];
            _right = new bool[Side * Side];
            _up = new bool[Side * Side];
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
                _walkable[Key(x,z)] = CapsuleFree(Coord(x), Coord(z));
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                int key = Key(x,z);
                if (!_walkable[key]) continue;
                _right[key] = x + 1 < Side && _walkable[Key(x+1,z)]
                    && CapsuleFree(Coord(x)+Step*.5f,Coord(z));
                _up[key] = z + 1 < Side && _walkable[Key(x,z+1)]
                    && CapsuleFree(Coord(x),Coord(z)+Step*.5f);
            }
        }

        private static bool Free(Vector2 point)
        {
            int x=Index(point.x), z=Index(point.y);
            return x>=0 && z>=0 && x<Side && z<Side && _walkable[Key(x,z)]
                && CapsuleFree(point.x,point.y);
        }

        private static List<Vector2> Route(Vector2 from, Vector2 target)
        {
            int sx=Index(from.x),sz=Index(from.y);
            int start=Key(sx,sz);
            int[] previous=Enumerable.Repeat(-1,Side*Side).ToArray();
            var queue=new Queue<int>(); queue.Enqueue(start); previous[start]=start;
            while(queue.Count>0)
            {
                int current=queue.Dequeue(),x=current%Side,z=current/Side;
                Vector2 point=new Vector2(Coord(x),Coord(z));
                if (Vector2.Distance(point,target)<=2.8f)
                {
                    var reverse=new List<Vector2>();
                    for(int key=current;key!=start;key=previous[key]) reverse.Add(new Vector2(Coord(key%Side),Coord(key/Side)));
                    reverse.Add(from); reverse.Reverse();
                    return reverse;
                }
                if(x+1<Side && _right[current]) Enqueue(Key(x+1,z),current);
                if(x>0 && _right[Key(x-1,z)]) Enqueue(Key(x-1,z),current);
                if(z+1<Side && _up[current]) Enqueue(Key(x,z+1),current);
                if(z>0 && _up[Key(x,z-1)]) Enqueue(Key(x,z-1),current);
            }
            return null;

            void Enqueue(int next,int parent)
            {
                if(previous[next]>=0)return;
                previous[next]=parent;queue.Enqueue(next);
            }
        }

        private static void Walk(List<Vector2> path,string id)
        {
            var actor=new GameObject("SiegeCapsule_"+id);
            actor.transform.position=new Vector3(path[0].x,1.05f,path[0].y);
            var body=actor.AddComponent<CharacterController>();
            body.height=RoaGameBootstrap.PlayerHeight;
            body.center=Vector3.zero;
            RoaPlayerController.ConfigureAuthoritativeCollision(body);
            try
            {
                foreach(Vector2 target in path.Skip(1))
                {
                    for(int attempt=0;attempt<12;attempt++)
                    {
                        Vector2 current=new Vector2(actor.transform.position.x,actor.transform.position.z);
                        Vector2 delta=target-current;
                        if(delta.magnitude<.09f)break;
                        delta=delta.normalized*Mathf.Min(delta.magnitude,.12f);
                        body.Move(new Vector3(delta.x,-.04f,delta.y));
                    }
                    Vector2 reached=new Vector2(actor.transform.position.x,actor.transform.position.z);
                    Require(Vector2.Distance(reached,target)<.2f,
                        "actual capsule blocked "+id+" at "+reached+" target "+target);
                }
            }
            finally { Object.DestroyImmediate(actor); }
        }

        private static void Capture(string output,string name,Vector3 eye,Vector3 focus,int width,int height)
        {
            var cameraObject=new GameObject("SiegeCaptureCamera");
            var camera=cameraObject.AddComponent<Camera>();
            camera.transform.position=eye;
            camera.transform.LookAt(focus);
            camera.fieldOfView=53;
            camera.nearClipPlane=.1f;
            camera.farClipPlane=300;
            camera.clearFlags=CameraClearFlags.Skybox;
            camera.allowHDR=false;
            var texture=new RenderTexture(width,height,24,RenderTextureFormat.ARGB32);
            camera.targetTexture=texture;
            // First render warms URP/material variants in a fresh batch editor.
            camera.Render();
            camera.Render();
            RenderTexture.active=texture;
            var image=new Texture2D(width,height,TextureFormat.RGB24,false);
            image.ReadPixels(new Rect(0,0,width,height),0,0);image.Apply();
            File.WriteAllBytes(Path.Combine(output,name+".png"),image.EncodeToPNG());
            camera.targetTexture=null;RenderTexture.active=null;
            Object.DestroyImmediate(image);Object.DestroyImmediate(texture);Object.DestroyImmediate(cameraObject);
        }

        private static void Require(bool condition,string reason)
        {
            if(!condition)throw new InvalidOperationException("[SIEGE ARENA PROBE] "+reason);
        }

        private static string Fingerprint(Transform root)
        {
            var lines = new List<string>();
            void Visit(Transform node, string prefix)
            {
                string name = prefix + "/" + node.name;
                string Number(float value) => value.ToString("R", CultureInfo.InvariantCulture);
                string Vector(Vector3 value) => Number(value.x) + "," + Number(value.y) + "," + Number(value.z);
                lines.Add(name + "|" + Vector(node.localPosition) + "|" + Vector(node.localEulerAngles)
                    + "|" + Vector(node.localScale));
                foreach (Collider box in node.GetComponents<Collider>())
                    lines.Add(name + "|COL|" + box.GetType().Name + "|" + box.enabled + "|"
                        + (box is BoxCollider cube ? Vector(cube.center) + "|" + Vector(cube.size) : ""));
                foreach (Renderer renderer in node.GetComponents<Renderer>())
                    lines.Add(name + "|REN|" + renderer.sharedMaterial?.name + "|" + renderer.enabled);
                foreach (TextMesh label in node.GetComponents<TextMesh>())
                    lines.Add(name + "|TEXT|" + label.text + "|" + label.font?.name);
                foreach (Transform child in node.Cast<Transform>().OrderBy(t => t.name, StringComparer.Ordinal))
                    Visit(child, name);
            }
            Visit(root, "");
            byte[] bytes = Encoding.UTF8.GetBytes(string.Join("\n", lines));
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
