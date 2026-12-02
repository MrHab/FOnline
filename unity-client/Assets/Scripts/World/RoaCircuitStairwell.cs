using Kromka.Authoring;
using UnityEngine;

namespace RealmOfAshes.World
{
    // Matches the six 38 cm treads inside the Circuit entrance prefab.
    public static class RoaCircuitStairwell
    {
        public const string LocationId="coreZone";
        public static readonly Rect Opening=Rect.MinMaxRect(-1.11f,.55f,1.11f,3.85f);

        public static Transform FindDoor(Renderer ground)
        {
            var room=ground.GetComponentInParent<RoaUnityLocationScene>();
            if(room==null||room.LocationId!=LocationId)return null;
            foreach(var marker in room.GetComponentsInChildren<KromkaPlacedObjectAuthoring>(true))
                if(marker.StableObjectId=="coreLabCircuit_door")return marker.transform;
            return null;
        }

        public static Mesh CutGround(Mesh source,Transform ground,Transform door)
        {
            return RoaRailTunnelMouthAccess.ClipRectangularOpening(source,ground,door,Opening);
        }

        public static bool TryGetHeight(Transform door,float x,float z,out float height)
        {
            height=0;
            if(door==null)return false;
            var origin=door.position;
            // Most characters/effects sample the large sector away from the doorway.
            if(Mathf.Abs(x-origin.x)>4.1f||Mathf.Abs(z-origin.z)>4.1f)return false;
            var point=door.InverseTransformPoint(new Vector3(x,origin.y,z));
            if(!Opening.Contains(new Vector2(point.x,point.z)))return false;
            int count=Mathf.Min(6,1+Mathf.FloorToInt((point.z-Opening.yMin)/.38f));
            height=origin.y+.02f-.17f*count;
            return true;
        }
    }
}
