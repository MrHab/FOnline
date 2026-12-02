#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Kromka;
using Kromka.Authoring;
using Kromka.EditorTools;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using RealmOfAshes.World;
using UnityEditor;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Visible, persisted furniture of the source-authored freight terminus.</summary>
    public static class RoaEasternRailTerminalBaker
    {
        const string RootName="EasternRailTerminal_AUTHORED",Folder="Assets/Art/Kromka/EasternRailTerminal";
        static JObject Terminal(RoaSectorSurface.Profile p)
        {
            if(!(p.railBarriers??Array.Empty<RoaSectorSurface.RailStructure>()).Any(b=>b.id=="relay_freight_terminal_buffer"))return null;
            return (JObject)JObject.Parse(File.ReadAllText("../data/kromka/straight-eastern-rail.json"))["terminal"];
        }
        static Vector3 At(RoaSectorSurface.Profile p,JToken q)=>new Vector3((q.Value<float>("x")-p.mapMinX-10)/20*p.width,(q.Value<float>("H160")/160-p.datum)*p.gain,(p.mapMinY+10-q.Value<float>("y"))/20*p.depth);
        static Material Material(string name,Color color)
        {
            if(!AssetDatabase.IsValidFolder(Folder))AssetDatabase.CreateFolder("Assets/Art/Kromka","EasternRailTerminal");
            string path=Folder+"/"+name+".mat";var material=AssetDatabase.LoadAssetAtPath<Material>(path);if(material!=null)return material;
            material=new Material(Shader.Find("Universal Render Pipeline/Lit")){name=name};material.SetColor("_BaseColor",color);material.SetFloat("_Smoothness",.15f);AssetDatabase.CreateAsset(material,path);return material;
        }
        static void Beam(Transform parent,string name,Vector3 position,Vector3 size,Quaternion rotation,Material material)
        {
            var part=GameObject.CreatePrimitive(PrimitiveType.Cube);part.name=name;part.transform.SetParent(parent,false);part.transform.localPosition=position;part.transform.localRotation=rotation;part.transform.localScale=size;
            Object.DestroyImmediate(part.GetComponent<Collider>());part.GetComponent<MeshRenderer>().sharedMaterial=material;
        }
        public static void Apply(RoaUnityLocationScene location,RoaSectorSurface.Profile p)
        {
            var terminal=Terminal(p);if(terminal==null)return;var existing=location.transform.Find(RootName);if(existing!=null)Object.DestroyImmediate(existing.gameObject);
            var root=new GameObject(RootName);root.transform.SetParent(location.transform,false);var buffer=new GameObject("Rail buffer stop");buffer.transform.SetParent(root.transform,false);
            var forward=terminal["forwardUnitNativeXZ"]??terminal["buffer"]?["forwardUnitNativeXZ"];
            if(forward==null)throw new InvalidOperationException("Terminal native forward vector missing");var f=new Vector3(forward.Value<float>("x"),0,forward.Value<float>("z")).normalized;
            buffer.transform.localPosition=At(p,terminal["buffer"]);buffer.transform.localRotation=Quaternion.LookRotation(f,Vector3.up);
            var terminalBarrier=p.railBarriers.Single(b=>b.id=="relay_freight_terminal_buffer");
            if(terminalBarrier.height<.5f||terminalBarrier.height>1.5f||terminalBarrier.halfWidth<1)throw new InvalidOperationException("Unsupported terminal buffer dimensions");
            var steel=Material("Weathered buffer steel",new Color(.20f,.24f,.23f));var warning=Material("Buffer warning ochre",new Color(.70f,.48f,.12f));
            foreach(float side in new[]{-(terminalBarrier.halfWidth-.4f),terminalBarrier.halfWidth-.4f})
            {
                Beam(buffer.transform,"Grounded rail skid",new Vector3(side,.09f,-.65f),new Vector3(.16f,.18f,1.9f),Quaternion.identity,steel);
                Beam(buffer.transform,"Buffer post",new Vector3(side,(terminalBarrier.height-.05f)*.5f,-.03f),new Vector3(.18f,terminalBarrier.height-.05f,.18f),Quaternion.identity,steel);
                var brace=new Vector3(0,terminalBarrier.height-.15f,1.1f);
                Beam(buffer.transform,"Diagonal brace",new Vector3(side,brace.y*.5f,-.58f),new Vector3(.14f,brace.magnitude,.14f),Quaternion.FromToRotation(Vector3.up,brace),steel);
            }
            Beam(buffer.transform,"Solid buffer beam",new Vector3(0,terminalBarrier.height-.15f,0),new Vector3(terminalBarrier.halfWidth*2,.30f,terminalBarrier.halfLength*2),Quaternion.identity,warning);
            // The existing source-authored terminal gate collider and server
            // RailStructure blocker provide the stop. Replace only its fence renderer.
            var gates=location.GetComponentsInChildren<RoaSectorRailInfrastructure>(true).SelectMany(r=>r.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r.name=="FreightLockedServiceGates"||r.name.StartsWith("FreightServiceWarning",StringComparison.Ordinal)).ToArray();
            var barriers=p.railBarriers.Where(b=>b.kind!="tunnel").ToArray();
            if(barriers.Length!=1||barriers[0].id!="relay_freight_terminal_buffer")throw new InvalidOperationException("Terminal fence finish requires its sole exact barrier owner");
            foreach(var gate in gates)gate.enabled=false;
        }
    }
}
#endif
