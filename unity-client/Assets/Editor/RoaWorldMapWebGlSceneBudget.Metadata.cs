#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using RealmOfAshes.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace RealmOfAshes.EditorTools
{
    public sealed partial class RoaWorldMapWebGlSceneBudget
    {
        public sealed class MetadataStripResult
        {
            public readonly Dictionary<string,Mesh> Sources=new Dictionary<string,Mesh>(StringComparer.Ordinal);
            public readonly List<RoaWorldMapSectorAppearance> Owners=new List<RoaWorldMapSectorAppearance>();
            public readonly List<RoaWorldExteriorSurface> ExteriorOwners=new List<RoaWorldExteriorSurface>();
            public int RemovedReferences,RemovedUniqueMeshes;
            public long RemovedRawVertexIndexBytes;
            public void Verify(RoaWorldMapHeightCatalog.Document original,RoaWorldMapPackedHeightCatalog.Document packed,
                IDictionary<string,RoaWorldMapHeightCatalog.Entry> oldEntries,IDictionary<string,RoaWorldMapPackedHeightCatalog.Entry> entries)
            {
                var seen=new HashSet<string>(StringComparer.Ordinal);
                foreach(var owner in Owners)
                {
                    Need(owner!=null && owner.PackedMetadata!=null,"Missing committed metadata owner.");
                    owner.PackedMetadata.VerifyBuildCapture(owner,original,packed,oldEntries,entries);
                    foreach(string context in owner.PackedMetadata.CapturedContexts()) Need(seen.Add(context)&&Sources.ContainsKey(context),"Metadata coverage changed.");
                }
                foreach(var owner in ExteriorOwners)
                {
                    Need(owner!=null && owner.PackedMetadata!=null,"Missing committed exterior metadata owner.");
                    owner.PackedMetadata.VerifyBuildCapture(owner,original,packed,oldEntries,entries);
                    foreach(string context in owner.PackedMetadata.CapturedContexts()) Need(seen.Add(context)&&Sources.ContainsKey(context),"Exterior metadata coverage changed.");
                }
                Need(seen.SetEquals(Sources.Keys),"Metadata height slot coverage changed.");
            }
        }
        sealed class MetadataPlan
        { public RoaWorldMapSectorAppearance Owner; public Mesh Ground; public Mesh[] Covers; public RoaWorldMapPackedHeightMetadataBinding Value; }
        sealed class ExteriorMetadataPlan
        { public RoaWorldExteriorSurface Owner; public Mesh Ground; public RoaWorldMapPackedHeightMetadataBinding Value; }
        static bool HeightSlot(MeshReference reference)
        {
            if(reference.Owner is RoaWorldExteriorSurface) return reference.Property==nameof(RoaWorldExteriorSurface.MobileMesh);
            if(!(reference.Owner is RoaWorldMapSectorAppearance)) return false;
            if(reference.Property==nameof(RoaWorldMapSectorAppearance.MobileGround)) return true;
            const string prefix="SurfaceCovers.Array.data[";
            if(!reference.Property.StartsWith(prefix,StringComparison.Ordinal)||!reference.Property.EndsWith("]",StringComparison.Ordinal)) return false;
            return int.TryParse(reference.Property.Substring(prefix.Length,reference.Property.Length-prefix.Length-1),out int slot)&&slot>=0;
        }
        static long RawBytes(Mesh mesh)
        {
            using var lease=MeshUtility.AcquireReadOnlyMeshData(mesh); var data=lease[0]; long bytes=0;
            for(int i=0;i<mesh.vertexBufferCount;i++) bytes=checked(bytes+data.GetVertexData<byte>(i).Length);
            return checked(bytes+(mesh.indexFormat==IndexFormat.UInt16?data.GetIndexData<ushort>().Length*2L:data.GetIndexData<uint>().Length*4L));
        }
        /// <summary>Only called after complete 214-slot identity, geometry and payload preflight and desktop pruning.
        /// Unknown/direct rendering/collider/script references retain the whole owner unchanged.</summary>
        static MetadataStripResult StripHeightOnlyMeshReferencesForProbe(Scene scene,RoaWorldMapHeightCatalog.Document original,
            RoaWorldMapPackedHeightCatalog.Document packed)
        {
            Need(scene.IsValid()&&scene.isLoaded&&scene.path==Kromka.KromkaLocationSceneCatalog.WorldMapScenePath
                &&packed.Target=="WebGL"&&original.SourceSceneFingerprint==packed.SourceSceneFingerprint,"Invalid metadata-only strip scope.");
            var oldEntries=original.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            var entries=packed.Entries.ToDictionary(e=>e.Context,StringComparer.Ordinal);
            var before=DirectMeshReferences(scene); var transforms=Transforms(scene); var renderers=Renderers(scene);
            var safe=new HashSet<Mesh>(before.GroupBy(r=>r.Mesh)
                .Where(g=>g.All(HeightSlot)&&g.Select(r=>r.Owner).Distinct().Count()==1).Select(g=>g.Key));
            var plans=new List<MetadataPlan>();
            foreach(var owner in scene.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RoaWorldMapSectorAppearance>(true)))
            {
                Need(owner.PackedMetadata==null,"Unexpected preexisting metadata binding in authored scene.");
                if(owner.MobileGround==null||!safe.Contains(owner.MobileGround)||owner.SurfaceCovers!=null&&owner.SurfaceCovers.Any(mesh=>mesh!=null&&!safe.Contains(mesh))) continue;
                var plan=new MetadataPlan{Owner=owner,Ground=owner.MobileGround,Covers=owner.SurfaceCovers};
                plan.Value=RoaWorldMapPackedHeightMetadataBinding.CaptureForBuild(owner,original,packed,oldEntries,entries); plans.Add(plan);
            }
            var exteriorPlans=new List<ExteriorMetadataPlan>();
            foreach(var owner in scene.GetRootGameObjects().SelectMany(root=>root.GetComponentsInChildren<RoaWorldExteriorSurface>(true)))
            {
                Need(owner.PackedMetadata==null,"Unexpected preexisting exterior metadata binding in authored scene.");
                // A render/collider/other-script alias keeps the entire source. A prior exact
                // render-bundle strip may leave this height slot as the final direct reference.
                if(owner.MobileMesh==null||!safe.Contains(owner.MobileMesh)) continue;
                exteriorPlans.Add(new ExteriorMetadataPlan{Owner=owner,Ground=owner.MobileMesh,
                    Value=RoaWorldMapPackedHeightMetadataBinding.CaptureForBuild(owner,original,packed,oldEntries,entries)});
            }
            var result=new MetadataStripResult();
            try
            {
                // Every selected owner's complete immutable value was constructed before any ref is cleared.
                foreach(var plan in plans)
                {
                    plan.Owner.PackedMetadata=plan.Value; plan.Owner.MobileGround=null;
                    plan.Owner.SurfaceCovers=new Mesh[plan.Covers?.Length??0];
                }
                foreach(var plan in exteriorPlans)
                { plan.Owner.PackedMetadata=plan.Value; plan.Owner.MobileMesh=null; }
                var firstDependencies=new HashSet<UnityEngine.Object>(EditorUtility.CollectDependencies(scene.GetRootGameObjects()));
                // Unknown indirect/prefab dependencies retain the complete original owner. Cross-owner sharing was excluded above.
                foreach(var plan in plans)
                {
                    bool retained=firstDependencies.Contains(plan.Ground)||(plan.Covers!=null&&plan.Covers.Any(mesh=>mesh!=null&&firstDependencies.Contains(mesh)));
                    if(retained)
                    { plan.Owner.PackedMetadata=null; plan.Owner.MobileGround=plan.Ground; plan.Owner.SurfaceCovers=plan.Covers; continue; }
                    result.Owners.Add(plan.Owner);
                    result.Sources.Add(RoaWorldMapHeightCatalog.SectorContext(plan.Owner.name,plan.Owner.MapMin,plan.Owner.MapMax,RoaWorldMapHeightCatalog.MobileRole),plan.Ground);
                    result.RemovedReferences++;
                    if(plan.Covers!=null) for(int i=0;i<plan.Covers.Length;i++) if(plan.Covers[i]!=null)
                    { result.Sources.Add(RoaWorldMapHeightCatalog.SectorContext(plan.Owner.name,plan.Owner.MapMin,plan.Owner.MapMax,RoaWorldMapHeightCatalog.CoverRole(i)),plan.Covers[i]); result.RemovedReferences++; }
                }
                foreach(var plan in exteriorPlans)
                {
                    if(firstDependencies.Contains(plan.Ground))
                    { plan.Owner.PackedMetadata=null; plan.Owner.MobileMesh=plan.Ground; continue; }
                    result.ExteriorOwners.Add(plan.Owner);
                    result.Sources.Add(RoaWorldMapHeightCatalog.ExteriorContext(plan.Owner.name,RoaWorldMapHeightCatalog.MobileRole),plan.Ground);
                    result.RemovedReferences++;
                }
                var after=DirectMeshReferences(scene);
                Need(before.Length-after.Length==result.RemovedReferences,"Unexpected serialized Mesh reference delta.");
                bool Selected(MeshReference reference) => reference.Owner is RoaWorldMapSectorAppearance sector
                    ? result.Owners.Contains(sector) : reference.Owner is RoaWorldExteriorSurface exterior && result.ExteriorOwners.Contains(exterior);
                foreach(var reference in before.Where(r=>!HeightSlot(r)||!Selected(r)))
                {
                    using var serialized=new SerializedObject(reference.Owner); var property=serialized.FindProperty(reference.Property);
                    Need(property!=null&&property.objectReferenceValue==reference.Mesh,"Non-selected Mesh reference changed.");
                }
                var dependencies=new HashSet<UnityEngine.Object>(EditorUtility.CollectDependencies(scene.GetRootGameObjects()));
                var removed=result.Sources.Values.Distinct().ToArray();
                // If hidden prefab/dependency retention is discovered, restore all plans and fail; never count those bytes as removed.
                Need(removed.All(mesh=>!dependencies.Contains(mesh)),"A supposedly height-only Mesh remains indirectly retained; no removal admitted.");
                result.RemovedUniqueMeshes=removed.Length; foreach(var mesh in removed) result.RemovedRawVertexIndexBytes=checked(result.RemovedRawVertexIndexBytes+RawBytes(mesh));
                result.Verify(original,packed,oldEntries,entries); VerifySceneState(scene,transforms,renderers); return result;
            }
            catch
            {
                foreach(var plan in plans) if(plan.Owner!=null)
                { plan.Owner.PackedMetadata=null; plan.Owner.MobileGround=plan.Ground; plan.Owner.SurfaceCovers=plan.Covers; }
                foreach(var plan in exteriorPlans) if(plan.Owner!=null)
                { plan.Owner.PackedMetadata=null; plan.Owner.MobileMesh=plan.Ground; }
                throw;
            }
        }
    }
}
#endif
