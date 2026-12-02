#if UNITY_EDITOR
using System;
using System.Linq;
using Kromka.Authoring;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Exercises actual settlement snapshots after entering the saved city.</summary>
    public static class RoaStvorDressingProbe
    {
        public static JObject Check(RoaGameBootstrap client)
        {
            if (client.Loader.Current?.Id != "sluiceCity")
                throw new InvalidOperationException("Enter Stvor before checking its dressing");
            var presentation = client.SettlementLifePresentation;
            if (presentation == null) throw new InvalidOperationException("Missing settlement presentation");
            var city = client.Loader.CurrentGroundRenderer.transform.root;
            var objects = city.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true);
            var npcs = city.GetComponentsInChildren<KromkaNpcAuthoring>(true);
            var renderers = city.GetComponentsInChildren<Renderer>(true);
            var colliders = city.GetComponentsInChildren<Collider>(true);
            if (objects.Length == 0 || npcs.Length == 0)
                throw new InvalidOperationException("Saved city or its NPC anchors are missing");
            presentation.SetLocalWorldActive(true);
            for (int flags = 0; flags < 8; flags++)
            {
                var state = new JObject
                {
                    ["worldSiteId"] = "sluiceCity",
                    ["settlementScene"] = new JObject
                    {
                        ["revisionKey"] = "stvor-dressing-" + flags,
                        ["queue"] = (flags & 1) != 0,
                        ["barricades"] = (flags & 2) != 0,
                        ["repairCrew"] = (flags & 4) != 0
                    }
                };
                presentation.ApplyWorldState(state);
                presentation.ApplyWorldState(state); // repeated snapshots must stay clean
                presentation.SetLocalWorldActive(false);
                presentation.SetLocalWorldActive(true);
                presentation.ApplyWorldState(state);
                if (presentation.GetComponentsInChildren<Transform>(true)
                    .Any(t => t.name.StartsWith("KromkaSettlementLife:", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Generic floating dressing was recreated in Stvor");
            }
            if (objects.Any(o => o == null) || npcs.Any(n => n == null)
                || renderers.Any(r => r == null) || colliders.Any(c => c == null)
                || city.GetComponentsInChildren<Renderer>(true).Length != renderers.Length
                || city.GetComponentsInChildren<Collider>(true).Length != colliders.Length)
                throw new InvalidOperationException("Settlement cleanup changed authored city content");
            return new JObject { ["snapshotCombinations"] = 8, ["floatingDressingRoots"] = 0,
                ["retainedAuthoredObjects"] = objects.Length, ["retainedNpcAnchors"] = npcs.Length,
                ["retainedRenderers"] = renderers.Length, ["retainedColliders"] = colliders.Length };
        }
    }
}
#endif
