using Newtonsoft.Json.Linq;
using RealmOfAshes.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealmOfAshes.Game
{
    public sealed partial class RoaWorldLighting
    {
        public static bool IsCircuitHall(LocationDefinition location) => location?.Id == "coreLabCircuit";
        public bool CircuitInteriorActive => IsCircuitHall(_location);
        private bool ArtificialInteriorActive => CircuitInteriorActive || BankInteriorActive;

        // Continuous bounce from the overhead industrial strips. Point lights on the
        // equipment supply the stronger, local colour contrast on the machine faces.
        public static LightingSample EvaluateCircuitInterior(float hour)
        {
            return new LightingSample
            {
                Hour = NormalizeHour(hour),
                SunIntensity = 1.42f,
                SunShadows = true,
                HemiIntensity = 1f,
                Exposure = 1.1f,
                SkyColor = HexColor(0x101619),
                FogColor = HexColor(0x101619),
                HemiSkyColor = HexColor(0xcbd6da),
                HemiGroundColor = HexColor(0x858278),
                FillColor = HexColor(0xa8aca7),
                SunColor = HexColor(0xfff2df)
            };
        }

        // URP Lit reads the ambient SH coefficients for indirect diffuse lighting.
        // Changing only the three ambient colours leaves the additive scene's
        // previously adopted/baked probe in play until Unity updates its environment.
        private SphericalHarmonicsL2 _beforeCircuitBounce;
        private SphericalHarmonicsL2 _circuitBounce;
        private bool _circuitBounceApplied;

        private void ApplyCircuitBounce()
        {
            if (!_circuitBounceApplied)
            {
                _beforeCircuitBounce = RenderSettings.ambientProbe;
                _circuitBounce = new SphericalHarmonicsL2();
                _circuitBounce.AddAmbientLight(new Color(.43f, .44f, .43f));
                _circuitBounce.AddDirectionalLight(new Vector3(-.3f, .9f, -.3f).normalized,
                    new Color(.91f, .96f, 1f), .34f);
                _circuitBounce.AddDirectionalLight(Vector3.down, new Color(.86f, .78f, .65f), .16f);
                _circuitBounceApplied = true;
            }
            RenderSettings.ambientProbe = _circuitBounce;
        }

        private void ReleaseCircuitBounce()
        {
            if (!_circuitBounceApplied) return;
            // On an additive transfer the loader may already have adopted the
            // next room's environment before notifying the lighting controller.
            if (RenderSettings.ambientProbe.Equals(_circuitBounce))
                RenderSettings.ambientProbe = _beforeCircuitBounce;
            _circuitBounceApplied = false;
        }

        internal static Cubemap CircuitReflectionCube()
        {
            const int size = 16;
            var cube = new Cubemap(size, TextureFormat.RGBA32, true) { name = "Circuit ceiling and gallery reflections" };
            var pixels = new Color[size * size];
            for (int face = 0; face < 6; face++)
            {
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    Vector3 ray = CubeDirection((CubemapFace)face, 2f*(x+.5f)/size-1f, 2f*(y+.5f)/size-1f).normalized;
                    Color colour = Color.Lerp(new Color(.24f,.22f,.19f), new Color(.48f,.52f,.53f), ray.y*.5f+.5f);
                    if (ray.y > .46f && Mathf.Abs(ray.z) < .12f) colour = new Color(.91f,.97f,1f);
                    if (ray.z > .8f && Mathf.Abs(ray.y-.16f) < .08f) colour = new Color(1f,.79f,.52f);
                    pixels[y*size+x] = colour;
                }
                cube.SetPixels(pixels, (CubemapFace)face);
            }
            cube.Apply(true, true);
            return cube;
        }
    }

    [DisallowMultipleComponent]
    public sealed class RoaCircuitHallLights : MonoBehaviour
    {
        private static readonly Color Ready = new Color(1f, .54f, .15f);
        private static readonly Color Disconnected = new Color(.11f, .12f, .10f);
        private static readonly Color Powered = new Color(.56f, .81f, .86f);
        private static readonly Color Warning = new Color(1f, .19f, .055f);
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private MaterialPropertyBlock _properties;
        private RoaWorldEventsPresentation _events;
        private Lamp _boardA;
        private Lamp _boardB;
        private Lamp _machine;
        private Cubemap _roomReflection;
        private Material _litDeck;
        private LineRenderer _arc;
        private Vector3 _arcSpan;
        private float _nextArcChange;
        private int _arcPose;
        private bool _warning;

        private sealed class Lamp
        {
            public Renderer Lens;
            public Light Light;
        }

        public static void Bind(RoaUnityLocationScene scene, RoaWorldEventsPresentation events)
        {
            if (!scene.TryGetComponent(out RoaCircuitHallLights hall))
            {
                hall = scene.gameObject.AddComponent<RoaCircuitHallLights>();
                Shader deckShader = Resources.Load<Shader>("RealmOfAshes/CircuitDeckLighting");
                foreach (Renderer lens in scene.GetComponentsInChildren<Renderer>(true))
                {
                    if (deckShader != null && lens.TryGetComponent(out MeshFilter filter)
                        && filter.sharedMesh != null && filter.sharedMesh.name == "Deck")
                        hall.LightDeck(lens, deckShader);
                    switch (lens.name)
                    {
                        case "CircuitNodeLampA": hall._boardA = CreateLamp(lens, 6f); break;
                        case "CircuitNodeLampB": hall._boardB = CreateLamp(lens, 6f); break;
                        case "CircuitHazardLamp": hall._machine = CreateLamp(lens, 8f); break;
                    }
                }
                hall.BuildRoomReflections();
                // These two overhead fixtures cross-light the working faces and
                // insulators. The repeated floor pools use no additional light slots.
                hall.BuildTaskLight(new Vector3(-9.5f,6.60f,9.5f), new Vector3(0f,2f,19.5f),
                    new Color(.80f,.91f,1f), 140f);
                hall.BuildTaskLight(new Vector3(9.5f,6.60f,28.5f), new Vector3(2f,1.5f,19.5f),
                    new Color(1f,.88f,.69f), 95f);
                if (hall._machine != null) hall.BuildArc(hall._machine.Lens);
            }
            if (hall._events != null) hall._events.LabHallChanged -= hall.Refresh;
            hall._events = events;
            if (events != null) events.LabHallChanged += hall.Refresh;
            hall.Refresh(events?.CurrentLabHall);
        }

        private void LightDeck(Renderer deck, Shader shader)
        {
            var materials = deck.sharedMaterials;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i] == null || materials[i].name != "Slab") continue;
                if (_litDeck == null)
                {
                    _litDeck = new Material(materials[i]) { shader = shader, name = "Circuit concrete under ceiling strips" };
                }
                materials[i] = _litDeck;
                deck.sharedMaterials = materials;
                return;
            }
        }

        private void BuildRoomReflections()
        {
            _roomReflection = RoaWorldLighting.CircuitReflectionCube();
            var source = new GameObject("Circuit room reflection");
            source.transform.SetParent(transform, false);
            var probe = source.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Custom;
            probe.customBakedTexture = _roomReflection;
            probe.importance = 12;
            probe.intensity = .92f;
            probe.center = new Vector3(0f, 3.5f, 0f);
            probe.size = new Vector3(79f, 13f, 79f);
            probe.blendDistance = 0f;
        }

        private void BuildTaskLight(Vector3 origin, Vector3 target, Color colour, float intensity)
        {
            var source = new GameObject("Circuit overhead work light");
            source.transform.SetParent(transform, false);
            source.transform.localPosition = origin;
            source.transform.localRotation = Quaternion.LookRotation(target-origin);
            var light = source.AddComponent<Light>();
            light.type = LightType.Spot;
            light.color = colour;
            light.spotAngle = 91f;
            light.innerSpotAngle = 43f;
            light.range = 24f;
            light.intensity = intensity;
            light.shadows = LightShadows.None;
        }

        private static Lamp CreateLamp(Renderer lens, float range)
        {
            var source = new GameObject("Indicator spill");
            source.transform.SetParent(lens.transform, false);
            var light = source.AddComponent<Light>();
            light.type = LightType.Point;
            light.shadows = LightShadows.None;
            light.range = range;
            return new Lamp { Lens = lens, Light = light };
        }

        private void OnDestroy()
        {
            if (_events != null) _events.LabHallChanged -= Refresh;
            if (_roomReflection != null)
            {
                if (Application.isPlaying) Destroy(_roomReflection); else DestroyImmediate(_roomReflection);
            }
            if (_litDeck != null)
            {
                if (Application.isPlaying) Destroy(_litDeck); else DestroyImmediate(_litDeck);
            }
        }

        private void Refresh(JObject state)
        {
            if (state?["locationId"]?.ToString() != "coreLabCircuit") state = null;
            bool warn = state?["telegraph"]?.Value<bool>() == true;
            bool shielded = state?["guardShielded"]?.Value<bool>() == true;
            SetLamp(_machine, warn ? Warning : shielded ? Powered : Disconnected, warn ? 11f : shielded ? 7f : 0f);
            if (_arc != null)
            {
                _warning = warn;
                _arc.widthMultiplier = warn ? .055f : .035f;
                _arc.enabled = warn || shielded;
            }
            bool readyA = false, readyB = false;
            if (state?["nodes"] is JArray nodes)
            {
                foreach (var node in nodes)
                {
                    bool ready = node["readyInSeconds"]?.Value<int>() == 0;
                    switch (node["id"]?.ToString())
                    {
                        case "node_a": readyA = ready; break;
                        case "node_b": readyB = ready; break;
                    }
                }
            }
            SetLamp(_boardA, readyA ? Ready : Disconnected, readyA ? 4f : 0f);
            SetLamp(_boardB, readyB ? Ready : Disconnected, readyB ? 4f : 0f);
        }

        private void SetLamp(Lamp lamp, Color color, float intensity)
        {
            if (lamp == null || lamp.Lens == null) return;
            if (_properties == null) _properties = new MaterialPropertyBlock();
            lamp.Lens.GetPropertyBlock(_properties);
            _properties.SetColor(EmissionColorId, color * (intensity > 0f ? 2.2f : .12f));
            lamp.Lens.SetPropertyBlock(_properties);
            lamp.Light.color = color;
            lamp.Light.intensity = intensity;
            lamp.Light.enabled = intensity > 0f;
        }

        private void BuildArc(Renderer lens)
        {
            Transform rack = lens.transform.parent;
            Transform start = rack.Find("ArcA");
            Transform end = rack.Find("ArcB");
            if (start == null || end == null) return;
            _arc = start.gameObject.AddComponent<LineRenderer>();
            _arc.enabled = false;
            _arc.useWorldSpace = false;
            _arc.positionCount = 5;
            _arc.numCornerVertices = 1;
            _arc.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _arc.receiveShadows = false;
            _arc.sharedMaterial = lens.sharedMaterial;
            if (_properties == null) _properties = new MaterialPropertyBlock();
            _properties.Clear();
            _properties.SetColor(BaseColorId, new Color(.52f, .84f, 1f));
            _properties.SetColor(EmissionColorId, new Color(1.55f, 3.25f, 4.5f));
            _arc.SetPropertyBlock(_properties);
            _arcSpan = start.InverseTransformPoint(end.position);
            _arc.SetPosition(0, Vector3.zero);
            _arc.SetPosition(4, _arcSpan);
            SetArcPose();
        }

        private void Update()
        {
            if (_arc == null || !_arc.enabled || Time.time < _nextArcChange) return;
            _nextArcChange = Time.time + (_warning ? .085f : .145f);
            SetArcPose();
        }

        private void SetArcPose()
        {
            _arcPose = (_arcPose + 1) % 3;
            float lift = _arcPose == 0 ? .07f : _arcPose == 1 ? .045f : .095f;
            float lean = (_arcPose - 1) * .035f;
            _arc.SetPosition(1, _arcSpan * .24f + new Vector3(0f, lift, lean));
            _arc.SetPosition(2, _arcSpan * .53f + new Vector3(0f, -.018f, -lean));
            _arc.SetPosition(3, _arcSpan * .76f + new Vector3(0f, .12f - lift * .45f, lean));
        }
    }
}
