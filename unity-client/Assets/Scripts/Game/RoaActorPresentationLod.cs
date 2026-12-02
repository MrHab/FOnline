using UnityEngine;

namespace RealmOfAshes.Game
{
    /// <summary>Стоимость визуальной позы удалённого персонажа.</summary>
    public enum RoaActorPresentationTier
    {
        Hidden,
        Far,
        Near
    }

    /// <summary>
    /// Единое правило LOD для игроков и человекоподобных NPC. Оно не меняет
    /// серверное движение, коллайдеры или бой — только стоимость визуальной позы.
    /// </summary>
    public static class RoaActorPresentationLod
    {
        public const float DesktopNearDistance = 20f;
        public const float MobileNearDistance = 12f;
        public const float DesktopNearReentryDistance = 18f;
        public const float MobileNearReentryDistance = 10.5f;
        public static bool UseCrowdMesh(bool eligible,bool active,float pixels) =>
            eligible&&pixels>0&&pixels<=(active?88f:72f);

        public static bool IntersectsView(Plane[] planes,Vector3 feet,bool riding)
        {
            // Include held weapons and tall poses before suspending bone work.
            // Vehicle rigs need a larger margin than a standing character.
            var bounds=new Bounds(feet+Vector3.up*(riding?3f:2f),
                riding?new Vector3(14f,8f,14f):new Vector3(4f,5f,4f));
            return GeometryUtility.TestPlanesAABB(planes,bounds);
        }

        public static float PoseInterval(RoaActorPresentationTier tier, bool reduced) =>
            tier == RoaActorPresentationTier.Far ? (reduced ? .125f : .1f) : 0f;

        public static RoaActorPresentationTier Select(Vector3 actor, Vector3 observer,
                                                       bool visible, bool mobile,
                                                       RoaActorPresentationTier previous)
        {
            if (!visible) return RoaActorPresentationTier.Hidden;

            float limit = previous == RoaActorPresentationTier.Near
                ? (mobile ? MobileNearDistance : DesktopNearDistance)
                : (mobile ? MobileNearReentryDistance : DesktopNearReentryDistance);
            float dx = actor.x - observer.x;
            float dz = actor.z - observer.z;
            return dx * dx + dz * dz <= limit * limit
                ? RoaActorPresentationTier.Near
                : RoaActorPresentationTier.Far;
        }
    }

    /// <summary>Phase-preserving visual sampling; never catches up obsolete poses after a stall.</summary>
    public struct RoaRemotePoseCadence
    {
        private bool initialized;
        private double nextAt, previousAt, period, phase;
        public void Reset() => initialized = false;

        public bool Due(double now, float interval, int seed)
        {
            if (interval <= 0) { Reset(); return true; }
            if (!initialized || System.Math.Abs(period - interval) > .0000001 || now < previousAt)
            {
                // Unity object IDs can share their low bits. Mix the whole ID
                // and retain a continuous phase rather than eight coarse bins.
                uint bits = unchecked((uint)seed);
                bits ^= bits >> 16; bits = unchecked(bits * 0x7feb352dU);
                bits ^= bits >> 15; bits = unchecked(bits * 0x846ca68bU); bits ^= bits >> 16;
                phase = (bits & 0xffffff) / 16777216.0;
                period = interval; initialized = true; previousAt = now;
                nextAt = Next(now); return false;
            }
            previousAt = now;
            if (now < nextAt) return false;
            bool missedCycle = now - nextAt >= period;
            nextAt = Next(now);
            // Root motion and the source clip keep advancing. Spreading the
            // next visible samples avoids a whole crowd catching up at once.
            return !missedCycle;
        }

        private double Next(double now)
        {
            double next = (System.Math.Floor(now / period - phase) + 1 + phase) * period;
            return next > now ? next : next + period;
        }
    }
}
