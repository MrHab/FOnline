#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RealmOfAshes.Game;
using UnityEngine;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    public static partial class RoaStvorBank
    {
        static async Task EntranceShellPhotos(RoaGameBootstrap game)
        {
            const string folder="Logs/BankEntranceClosure/runtime";Directory.CreateDirectory(folder);
            if(!game.Loader.TryGetObjectRoot("stvor_bank_entrance",out var entry))throw new InvalidOperationException("Missing live bank entrance");
            RoaStvorBankEntranceClosure.VerifyShell(entry.transform);
            var rig=game.CameraRig;var camera=rig.GetComponent<Camera>();
            bool rigEnabled=rig.enabled,oldMobile=game.MobileControls!=null&&game.MobileControls.ForceVisible;
            var position=camera.transform.position;var rotation=camera.transform.rotation;float fov=camera.fieldOfView;
            var canvases=Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c=>c.enabled&&c.isRootCanvas).ToArray();
            try
            {
                rig.enabled=false;foreach(var canvas in canvases)canvas.enabled=false;
                foreach(var view in new[]{("front",0f,25f),("left",50f,30f),("right",-50f,30f)})
                {
                    camera.transform.rotation=Quaternion.Euler(view.Item3,view.Item2,0);
                    camera.transform.position=new Vector3(-28.75f,1.9f,33.25f)-camera.transform.forward*13;camera.fieldOfView=45;
                    await Task.Delay(500);
                    foreach(bool mobile in new[]{false,true})await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,view.Item1+(mobile?"-mobile.png":"-desktop.png"),mobile,folder);
                    var closure=entry.transform.Find("BankFacadeClosure");
                    var surfaces=closure.GetComponentsInChildren<MeshRenderer>();
                        JObject State(MeshRenderer r)=>new JObject{["renderer"]=r.name,["enabled"]=r.enabled,["materials"]=new JArray(r.sharedMaterials.Select(m=>new JObject{
                            ["name"]=m.name,["shader"]=m.shader.name,["queue"]=m.renderQueue,["alpha"]=m.HasProperty("_BaseColor")?m.GetColor("_BaseColor").a:1}))};
                    var state=new JObject{["ordinary"]=new JArray(surfaces.Select(State))};
                    File.WriteAllText(folder+"/"+view.Item1+"-materials.json",state.ToString());
                    if(Environment.GetEnvironmentVariable("ROA_BANK_ENTRANCE_DIAGNOSTIC")=="1")
                    {
                        var cutaway=Object.FindFirstObjectByType<RoaRoofCutaway>();bool enabled=cutaway!=null&&cutaway.enabled;
                        if(cutaway!=null)cutaway.enabled=false;
                        state["cutawayDisabled"]=new JArray(surfaces.Select(State));
                        var originals=surfaces.Select(r=>r.sharedMaterials).ToArray();
                        var flat=new Material(Shader.Find("Universal Render Pipeline/Unlit"));flat.SetColor("_BaseColor",new Color(.8f,.18f,.06f));
                        try
                        {
                            foreach(var surface in surfaces)surface.sharedMaterial=flat;
                            await RoaStvorPopulationProbe.Capture(game,1920,1080,view.Item1+"-diagnostic-flat.png",false,folder);
                        }
                        finally
                        {
                            for(int i=0;i<surfaces.Length;i++)surfaces[i].sharedMaterials=originals[i];
                            Object.DestroyImmediate(flat);if(cutaway!=null)cutaway.enabled=enabled;
                        }
                        File.WriteAllText(folder+"/"+view.Item1+"-materials.json",state.ToString());
                    }
                }
            }
            finally
            {
                camera.transform.SetPositionAndRotation(position,rotation);camera.fieldOfView=fov;rig.enabled=rigEnabled;
                if(game.MobileControls!=null)game.MobileControls.ForceVisible=oldMobile;
                foreach(var canvas in canvases)if(canvas!=null)canvas.enabled=true;
            }
        }
        // Opt-in visual review of the live city, with its ordinary lights/materials/cutaway active.
        // No object or player is moved and all camera/UI state is restored before the bank journey.
        static async Task StreetPhotos(RoaGameBootstrap game)
        {
            const string folder="Logs/StvorStreetFinish/runtime";Directory.CreateDirectory(folder);
            var rig=game.CameraRig;var camera=rig.GetComponent<Camera>();
            bool rigEnabled=rig.enabled,oldMobile=game.MobileControls!=null&&game.MobileControls.ForceVisible;
            var position=camera.transform.position;var rotation=camera.transform.rotation;float fov=camera.fieldOfView;
            var canvases=Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None).Where(c=>c.enabled&&c.isRootCanvas).ToArray();
            var views=new[]{
                ("civic",new Vector3(-23,2.2f,36),24f,0f,42f),
                ("clinic",new Vector3(-20.25f,2.1f,28.75f),16f,-55f,38f),
                ("warehouse",new Vector3(38,5,45),32f,-35f,38f),
                ("housing",new Vector3(-49,1,-17),30f,20f,42f),
                ("checkpoint",new Vector3(17.9f,3.2f,68),15f,145f,38f),
                ("checkpoint-inner",new Vector3(17.9f,3.8f,68),11f,-35f,30f),
                ("powerhouse",new Vector3(-63,.3f,23),17f,145f,38f)};
            try
            {
                rig.enabled=false;foreach(var canvas in canvases)canvas.enabled=false;
                foreach(var view in views)
                {
                    camera.transform.rotation=Quaternion.Euler(view.Item5,view.Item4,0);
                    camera.transform.position=view.Item2-camera.transform.forward*view.Item3;camera.fieldOfView=45;
                    await Task.Delay(500);
                    foreach(bool mobile in new[]{false,true})
                        await RoaStvorPopulationProbe.Capture(game,mobile?1280:1920,mobile?720:1080,view.Item1+(mobile?"-mobile.png":"-desktop.png"),mobile,folder);
                }
            }
            finally
            {
                camera.transform.SetPositionAndRotation(position,rotation);camera.fieldOfView=fov;rig.enabled=rigEnabled;
                if(game.MobileControls!=null)game.MobileControls.ForceVisible=oldMobile;
                foreach(var canvas in canvases)if(canvas!=null)canvas.enabled=true;
            }
        }
    }
}
#endif
