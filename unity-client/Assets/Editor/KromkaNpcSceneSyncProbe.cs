using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using RealmOfAshes.EditorTools;
using UnityEditor;
using UnityEngine;

public static class KromkaNpcSceneSyncProbe
{
    [MenuItem("Realm of Ashes/Tests/NPC Scene Placement Filter")]
    public static void Run()
    {
        var definition = JObject.Parse(@"{'objects':[
          {'id':'city-registrar','entity':{'kind':'npc','service':'registrar'}},
          {'id':'scene-merchant','entity':{'kind':'npc','scenePlaced':true}},
          {'id':'runtime-stalker','entity':{'kind':'npc','scenePlaced':false}},
          {'id':'runtime-caravan','entity':{'kind':'npc','scenePlaced':false,'service':'trade'}},
          {'id':'hostile','entity':{'kind':'npc','hostileToPlayer':true}}
        ]}");
        MethodInfo filter = typeof(KromkaNpcSceneSync).GetMethod("FriendlyNpcs",
            BindingFlags.Static | BindingFlags.NonPublic);
        if (filter == null) throw new Exception("NPC scene placement filter is unavailable.");
        var included = (IEnumerable<JObject>)filter.Invoke(null, new object[] { definition });
        string[] ids = included.Select(row => row["id"]?.ToString()).OrderBy(id => id).ToArray();
        if (!ids.SequenceEqual(new[] { "city-registrar", "scene-merchant" }))
            throw new Exception("Runtime NPCs were placed in authored scenes, or scene NPCs were lost: "
                + string.Join(",", ids));
        Debug.Log("[ROA] NPC scene placement filter probe passed.");
    }
}
