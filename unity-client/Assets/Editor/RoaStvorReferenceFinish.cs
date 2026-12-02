#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using RealmOfAshes.World;
using Object=UnityEngine.Object;

namespace RealmOfAshes.EditorTools
{
    // Additive visual details only. Original meshes, transforms and all colliders are retained.
    public static class RoaStvorReferenceFinish
    {
        public const string RootName="VisualReferenceFinish";
        public const float VaultCenterY=1.95f;
        const string Art="Assets/Art/Kromka/StvorVisualPilot";
        static int serial; static string scope;
        static readonly Dictionary<Mesh,Mesh> persisted=new Dictionary<Mesh,Mesh>();
        static T Save<T>(T asset,string label) where T:Object
        {
            string path=Art+"/"+scope+"_"+label+".asset";
            var prior=AssetDatabase.LoadAssetAtPath<T>(path);
            if(prior==null){AssetDatabase.CreateAsset(asset,path);return asset;}
            EditorUtility.CopySerialized(asset,prior);Object.DestroyImmediate(asset);EditorUtility.SetDirty(prior);return prior;
        }
        static Material Mat(string name,Color color,float metal=0,float smooth=.25f)
        {
            string path=Art+"/Finish_"+name+".mat";
            var m=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(m==null){m=new Material(Shader.Find("Universal Render Pipeline/Lit"));AssetDatabase.CreateAsset(m,path);}
            m.name=name;m.SetColor("_BaseColor",color);m.SetFloat("_Metallic",metal);m.SetFloat("_Smoothness",smooth);m.enableInstancing=true;EditorUtility.SetDirty(m);return m;
        }
        static GameObject Root(Transform parent)
        {
            var old=parent.Find(RootName);if(old!=null)Object.DestroyImmediate(old.gameObject);
            var go=new GameObject(RootName);go.transform.SetParent(parent,false);return go;
        }
        static void Record(Renderer r){EditorUtility.SetDirty(r);if(PrefabUtility.IsPartOfPrefabInstance(r))PrefabUtility.RecordPrefabInstancePropertyModifications(r);}
        // Explicit approved placement correction. Horizontal gameplay footprint and interaction ID stay fixed.
        public static void PlaceVault(RoaUnityLocationScene location)
        {
            var vault=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="stvor_bank_vault");
            var collision=vault.GetComponentsInChildren<BoxCollider>(true).Single(c=>c.name=="Vault door collision");
            if(Mathf.Abs(collision.transform.position.x)>.001f || Mathf.Abs(collision.transform.position.z-9.37f)>.001f
                || Mathf.Abs(collision.size.x-5.32f)>.001f || Mathf.Abs(collision.size.z-.65f)>.001f)
                throw new InvalidOperationException("Vault footprint changed; inspect before placing the door");
            collision.transform.position=new Vector3(0,VaultCenterY,9.37f);
            collision.size=new Vector3(5.32f,3.46f,.65f);
            EditorUtility.SetDirty(collision);EditorUtility.SetDirty(collision.transform);
            var sign=vault.GetComponentsInChildren<Transform>(true).Single(t=>t.name==RoaMountedSign.RootName);
            var position=sign.position;position.y=3.2f;sign.position=position;EditorUtility.SetDirty(sign);
        }
        public static void Apply(RoaUnityLocationScene location,bool bank)
        {
            scope=bank?"BankReference":"EntranceReference";serial=0;persisted.Clear();
            if(bank)Bank(location);else Entrance(location);
        }
        static RoaStvorInfrastructureGeometry.Builder Builder(GameObject root)=>new RoaStvorInfrastructureGeometry.Builder(root,o=>{
            // Builder owns newly created meshes; keep stable assets on subsequent authoring runs.
            string path=Art+"/"+scope+"_detail_"+(serial++)+".asset";
            var prior=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(prior!=null){EditorUtility.CopySerialized(o,prior);EditorUtility.SetDirty(prior);persisted[(Mesh)o]=prior;}
            else AssetDatabase.CreateAsset(o,path);
        });
        static void PersistBuilder(GameObject root)
        {
            // Flush keeps its freshly created reference; point it at the existing stable asset when rerunning.
            foreach(var f in root.GetComponentsInChildren<MeshFilter>().Where(f=>!AssetDatabase.Contains(f.sharedMesh)))
            {
                if(persisted.TryGetValue(f.sharedMesh,out var saved)){var old=f.sharedMesh;f.sharedMesh=saved;Object.DestroyImmediate(old);}
            }
        }
        static void Bank(RoaUnityLocationScene location)
        {
            var vault=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="stvor_bank_vault");
            foreach(var r in vault.GetComponentsInChildren<MeshRenderer>(true))
                if(!r.GetComponentsInParent<Transform>().Any(t=>t.name==RoaMountedSign.RootName||t.name==RootName)) {r.enabled=false;Record(r);}
            var root=Root(vault);var b=Builder(root);
            var steel=Mat("Aged_teal_steel",new Color(.235f,.31f,.32f),.38f,.32f);
            var edge=Mat("Steel_machined_edges",new Color(.33f,.39f,.40f),.42f,.28f);
            var face=Mat("Vault_face_paint",new Color(.235f,.31f,.32f),.52f,.43f);
            var crossbar=Mat("Vault_crossbar_paint",new Color(.235f,.31f,.32f),.48f,.30f);
            var graphite=Mat("Recessed_graphite",new Color(.105f,.14f,.145f),.35f,.3f);
            var brass=Mat("Aged_brass",new Color(.58f,.39f,.18f),.28f,.19f);
            var brassEdge=Mat("Brass_edges",new Color(.7f,.5f,.23f),.3f,.23f);
            foreach(var m in new[]{steel,edge,face,crossbar}) {
                m.shader=Shader.Find("Kromka/StvorVaultSteel");
                if(m.shader==null)throw new InvalidOperationException("Vault steel shader missing");
                m.SetFloat("_VaultCenterY",VaultCenterY);
                m.SetFloat("_FinishMode",m==face?1:m==crossbar?2:0);
                EditorUtility.SetDirty(m);
            }
            Disc(root.transform,"Wall socket",new Vector3(0,3,9.49f),1.69f,1.69f,.17f,64,graphite);
            Disc(root.transform,"Bevelled toothed door",new Vector3(0,3,9.23f),1.53f,1.73f,.29f,16,steel);
            Disc(root.transform,"Machined outer retaining ring",new Vector3(0,3,9.04f),1.32f,1.32f,.08f,64,edge);
            Disc(root.transform,"Dark retaining ring",new Vector3(0,3,8.985f),1.25f,1.25f,.05f,64,graphite);
            Disc(root.transform,"Steel face",new Vector3(0,3,8.94f),1.14f,1.14f,.06f,64,face);
            b.WorldBox("Locking crossbar",new Vector3(0,3,8.82f),new Vector3(4.4f,.36f,.18f),Vector3.right,crossbar,false,.035f);
            foreach(float x in new[]{-1.94f,1.94f})
            {
                b.WorldBox("Locking bracket backing",new Vector3(x,3,9.16f),new Vector3(.57f,.69f,.48f),Vector3.right,graphite,false,.035f);
                b.WorldBox("Brass locking keeper",new Vector3(x,3,8.75f),new Vector3(.46f,.58f,.15f),Vector3.right,brass,false,.025f);
                foreach(float dx in new[]{-.15f,.15f})foreach(float dy in new[]{-.2f,.2f})
                    Disc(root.transform,"Keeper fastener "+x+" "+dx+" "+dy,new Vector3(x+dx,3+dy,8.65f),.035f,.04f,.025f,6,brassEdge);
            }
            for(int i=0;i<12;i++){float a=i*Mathf.PI/6;Disc(root.transform,"Face bolt "+i,new Vector3(Mathf.Cos(a),3+Mathf.Sin(a),8.88f),.045f,.052f,.045f,6,brass);}
            Disc(root.transform,"Wheel spindle",new Vector3(0,3,8.62f),.13f,.13f,.24f,24,brass);
            for(int i=0;i<6;i++){float a=i*Mathf.PI/3;b.WorldBeam(new Vector3(0,3,8.47f),new Vector3(.5f*Mathf.Cos(a),3+.5f*Mathf.Sin(a),8.47f),.038f,brassEdge);}
            Ring(root.transform,new Vector3(0,3,8.47f),.57f,.49f,.06f,brassEdge);
            b.Flush();PersistBuilder(root);
            root.transform.position+=Vector3.up*(VaultCenterY-3f);
            var contactRoot=Root(location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="stvor_bank_floor"));
            Contacts(contactRoot,location);
            foreach(var lamp in location.GetComponentsInChildren<Light>(true)){
                bool accent=lamp.transform.position.z>4;lamp.color=accent?new Color(1,.87f,.69f):new Color(.94f,.97f,1);
                lamp.intensity=accent?1.6f:1.1f;lamp.range=accent?6:9;lamp.shadows=LightShadows.None;EditorUtility.SetDirty(lamp);
            }
        }
        static void Disc(Transform parent,string name,Vector3 center,float innerRadius,float outerRadius,float depth,int teeth,Material mat)
        {
            int n=teeth*4;var v=new List<Vector3>();var t=new List<int>();float bevel=.025f;
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d){int k=v.Count;v.AddRange(new[]{a,b,c,d});t.AddRange(new[]{k,k+1,k+2,k,k+2,k+3});}
            Vector3 P(int i,float inset,float z){float a=i*2*Mathf.PI/n,r=(i%4==1||i%4==2?outerRadius:innerRadius)-inset;return new Vector3(Mathf.Cos(a)*r,Mathf.Sin(a)*r,z);}
            for(int i=0;i<n;i++){
                int j=(i+1)%n;Vector3 a=P(i,bevel,-depth/2),c=P(j,bevel,-depth/2);
                Quad(Vector3.zero+Vector3.back*depth/2,c,a,a);
                Quad(a,c,P(j,0,-depth/2+bevel),P(i,0,-depth/2+bevel));
                Quad(P(i,0,-depth/2+bevel),P(j,0,-depth/2+bevel),P(j,0,depth/2),P(i,0,depth/2));
            }
            Mesh mesh=new Mesh{name=name};mesh.SetVertices(v);mesh.SetTriangles(t,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
            string label="disc_"+name.Replace(' ','_').Replace(',','_');mesh=Save(mesh,label);
            var go=new GameObject(name);go.transform.SetParent(parent,false);go.transform.position=center;
            go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=mat;
        }
        static void Ring(Transform parent,Vector3 c,float outer,float inner,float depth,Material material)
        {
            var root=new GameObject("Handwheel rim");root.transform.SetParent(parent,false);
            var b=Builder(root);for(int i=0;i<48;i++){float a=i*Mathf.PI/24,z=(i+1)*Mathf.PI/24;
                b.WorldBeam(c+new Vector3(Mathf.Cos(a),Mathf.Sin(a),0)*(outer+inner)/2,c+new Vector3(Mathf.Cos(z),Mathf.Sin(z),0)*(outer+inner)/2,(outer-inner)/2,material);}
            b.Flush();PersistBuilder(root);
        }
        static void Entrance(RoaUnityLocationScene location)
        {
            var entry=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="stvor_bank_entrance");
            var root=Root(entry);var b=Builder(root);
            var metal=Mat("Door_frames",new Color(.19f,.23f,.23f),.45f,.36f);
            var glass=Mat("Blue_grey_glass",new Color(.18f,.27f,.3f),.25f,.75f);
            var reflection=Mat("Glass_sky_reflection",new Color(.28f,.36f,.38f),.22f,.7f);
            foreach(var r in entry.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name.EndsWith("Door_L")||r.name.EndsWith("Door_R")))
            {
                var bounds=r.bounds;float z=bounds.min.z-.018f,x=bounds.center.x,w=bounds.size.x*.82f;
                r.sharedMaterial=metal;Record(r);
                float low=bounds.min.y+.67f,high=bounds.max.y-.14f;
                b.WorldBox("Door glazing",new Vector3(x,(low+high)/2,z),new Vector3(w,high-low,.025f),Vector3.right,glass,false,0);
                b.WorldTriangle(new Vector3(x-w/2,low+.12f,z-.016f),new Vector3(x-w/2,high,z-.016f),new Vector3(x+w/2,high,z-.016f),reflection);
                float handleX=x+(x<entry.position.x?1:-1)*(w*.35f);
                b.WorldBox("Door pull",new Vector3(handleX,low-.16f,z-.065f),new Vector3(.035f,.28f,.07f),Vector3.right,metal,false,.008f);
            }
            // Civic windows already have fitted frames. Fill the actual opening behind each mullion.
            foreach(var building in location.GetComponentsInChildren<Transform>(true).Where(t=>t.name=="stvor_townhall"||t.name=="stvor_clinic"))
            foreach(var r in building.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.name=="WindowMullion"))
            {
                var bb=r.bounds;bool front=bb.size.x<bb.size.z;
                var axis=front?Vector3.right:Vector3.forward;var normal=front?Vector3.forward:Vector3.right;
                float sign=Vector3.Dot(bb.center-building.position,normal)>0?1:-1;
                var frames=building.GetComponentsInChildren<MeshRenderer>().Where(f=>f.name=="WindowFrame"
                    && Mathf.Abs(Vector3.Dot(f.bounds.center-bb.center,normal))<.08f
                    && Mathf.Abs(f.bounds.center.y-bb.center.y)<.08f)
                    .Select(f=>Mathf.Abs(Vector3.Dot(f.bounds.center-bb.center,axis))).Where(d=>d>.1f).OrderBy(d=>d).Take(2).ToArray();
                if(frames.Length!=2)throw new InvalidOperationException("Window opening has no paired frame: "+building.name);
                var center=bb.center-normal*sign*.055f;float half=frames.Min()-.018f,h=bb.size.y;
                var a=center-axis*half-Vector3.up*h*.48f;var c=center+axis*half+Vector3.up*h*.48f;
                bool reverse=front?sign>0:sign<0;var top=a+Vector3.up*h*.96f;var bottom=c-Vector3.up*h*.96f;
                if(reverse)b.WorldQuad(a,bottom,c,top,glass);else b.WorldQuad(a,top,c,bottom,glass);
                Vector3 offset=normal*sign*.008f;
                if(reverse)b.WorldTriangle(a+offset,c+offset,top+offset,reflection);else b.WorldTriangle(a+offset,top+offset,c+offset,reflection);
            }
            var roof=Mat("Standing_seam_roof",new Color(.21f,.32f,.34f),.22f,.29f);
            var seam=Mat("Roof_seam_edges",new Color(.29f,.39f,.4f),.26f,.29f);
            var clinic=location.GetComponentsInChildren<Transform>(true).Single(t=>t.name=="stvor_clinic");
            var previousClinicFinish=clinic.Find(RootName);
            if(previousClinicFinish!=null)Object.DestroyImmediate(previousClinicFinish.gameObject);
            var brick=Mat("Civic_brick_relief",new Color(.29f,.19f,.15f));brick.shader=Shader.Find("Kromka/CivicBrickFinish");brick.SetColor("_Mortar",new Color(.32f,.27f,.22f));EditorUtility.SetDirty(brick);
            foreach(var building in location.GetComponentsInChildren<Transform>(true).Where(t=>t.name=="stvor_townhall"||t.name=="stvor_clinic"))
            foreach(var r in building.GetComponentsInChildren<MeshRenderer>()){
                if(r.name.Contains("Roof") && (r.sharedMaterial.name.Contains("Metal")||r.sharedMaterial==roof||r.sharedMaterial==seam)){
                    var mesh=r.GetComponent<MeshFilter>().sharedMesh;
                    r.sharedMaterial=mesh.bounds.size.x<.06f?seam:roof;Record(r);
                }
                if(building.name=="stvor_townhall"&&r.name=="MasonryWall"){r.sharedMaterial=brick;Record(r);}
            }
            b.Flush();PersistBuilder(root);
            RoaStvorGlazingSections.Apply(root);
            var flatRoof=clinic.GetComponentsInChildren<MeshRenderer>().Single(r=>r.name=="CivicRoof"&&r.sharedMaterial==roof);
            var roofBounds=flatRoof.bounds;
            var roofRoot=Root(clinic);var roofBuilder=Builder(roofRoot);
            for(float x=roofBounds.min.x+.45f;x<roofBounds.max.x-.3f;x+=.9f)
                roofBuilder.WorldBox("Standing seam",new Vector3(x,roofBounds.max.y+.0125f,roofBounds.center.z),
                    new Vector3(.025f,.025f,roofBounds.size.z-.5f),Vector3.right,seam,false,.004f);
            foreach(var part in roofBuilder.Flush())part.name="CivicRoof";
            PersistBuilder(roofRoot);
            RoaStvorExteriorFinish.Apply(location);
        }
        static void Contacts(GameObject root,RoaUnityLocationScene location)
        {
            var vertices=new List<Vector3>();var colors=new List<Color>();var indices=new List<int>();
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,float aa,float ab,float ac,float ad){int k=vertices.Count;vertices.AddRange(new[]{a,b,c,d}.Select(root.transform.InverseTransformPoint));foreach(float alpha in new[]{aa,ab,ac,ad})colors.Add(new Color(.075f,.065f,.05f,alpha));indices.AddRange(new[]{k,k+1,k+2,k,k+2,k+3});}
            // Soft floor/wall intersections, fixed to the existing concrete shell.
            foreach(float x in new[]{-7.6f,7.6f}){
                float inside=x-Mathf.Sign(x)*.85f;
                Quad(new Vector3(x,.014f,-9.95f),new Vector3(x,.014f,9.95f),new Vector3(inside,.014f,9.95f),new Vector3(inside,.014f,-9.95f),.48f,.48f,0,0);
            }
            foreach(float z in new[]{-9.95f,9.95f}){
                float inside=z-Mathf.Sign(z)*.85f;
                Quad(new Vector3(-7.6f,.016f,z),new Vector3(7.6f,.016f,z),new Vector3(7.6f,.016f,inside),new Vector3(-7.6f,.016f,inside),.48f,.48f,0,0);
            }
            // Soft static contacts for existing furniture, using its actual measured footprint.
            foreach(var item in location.GetComponentsInChildren<Transform>(true).Where(t=>t.name.StartsWith("bank_archive_")||t.name.StartsWith("bank_waiting_")||t.name=="bank_registry"||t.name=="bank_registry_chair")){
                var renderers=item.GetComponentsInChildren<MeshRenderer>().Where(r=>r.enabled).ToArray();if(renderers.Length==0)continue;
                var bounds=renderers[0].bounds;foreach(var r in renderers.Skip(1))bounds.Encapsulate(r.bounds);
                var c=new Vector3(bounds.center.x,.018f,bounds.center.z);float rx=bounds.extents.x+.13f,rz=bounds.extents.z+.13f;
                for(int i=0;i<24;i++){float a=i*Mathf.PI/12,b=(i+1)*Mathf.PI/12;var p=c+new Vector3(Mathf.Cos(a)*rx,0,Mathf.Sin(a)*rz);var q=c+new Vector3(Mathf.Cos(b)*rx,0,Mathf.Sin(b)*rz);Quad(c,p,q,c,.25f,0,0,.25f);}
                var feet=item.GetComponentsInChildren<MeshFilter>().Where(f=>f.sharedMesh!=null)
                    .SelectMany(f=>f.sharedMesh.vertices.Select(f.transform.TransformPoint)).Where(p=>p.y<bounds.min.y+.045f)
                    .GroupBy(p=>new Vector2Int(Mathf.RoundToInt(p.x/.18f),Mathf.RoundToInt(p.z/.18f)))
                    .Select(g=>g.Aggregate(Vector3.zero,(a,p)=>a+p)/g.Count()).Take(48);
                foreach(var foot in feet){var at=new Vector3(foot.x,.02f,foot.z);
                    for(int i=0;i<16;i++){float a=i*Mathf.PI/8,b=(i+1)*Mathf.PI/8;Quad(at,at+new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*.19f,at+new Vector3(Mathf.Cos(b),0,Mathf.Sin(b))*.19f,at,.48f,0,0,.48f);}}
            }
            var mesh=new Mesh{name="Baked static contact falloff"};mesh.SetVertices(vertices);mesh.SetColors(colors);mesh.SetTriangles(indices,0);mesh.RecalculateBounds();mesh=Save(mesh,"ContactShade");
            var material=AssetDatabase.LoadAssetAtPath<Material>(Art+"/StaticContact.mat");if(material==null){material=new Material(Shader.Find("Kromka/StaticContactShade"));AssetDatabase.CreateAsset(material,Art+"/StaticContact.mat");}
            root.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=root.AddComponent<MeshRenderer>();renderer.sharedMaterial=material;renderer.shadowCastingMode=ShadowCastingMode.Off;
        }
    }
}
#endif
