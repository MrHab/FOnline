using UnityEngine;

namespace RealmOfAshes.Game
{
    // The exported IK pole crosses the hip-to-foot line during the swing.
    // Stabilize the bend plane after sampling, keeping the planted foot pose.
    [DisallowMultipleComponent]
    public sealed class RoaCreatureLegBend : MonoBehaviour
    {
        private Animation _player;
        private AnimationState _walk, _run;
        private Transform _left, _right;
        private float _direction;

        public static RoaCreatureLegBend Bind(string modelKey, Transform model, Animation player)
        {
            bool frontLegs = modelKey == "kromkaLantern";
            bool hindPaws = modelKey == "kromkaRat";
            if (player == null || (!frontLegs && !hindPaws && modelKey != "kromkaBurned")) return null;
            string leftName = hindPaws ? "BackFootL" : frontLegs ? "FrontFootL" : "foot_l";
            string rightName = hindPaws ? "BackFootR" : frontLegs ? "FrontFootR" : "foot_r";
            Transform left = null, right = null;
            foreach (Transform bone in model.GetComponentsInChildren<Transform>(true))
            {
                string key = bone.name.Replace(".", "");
                if (key == leftName) left = bone;
                if (key == rightName) right = bone;
            }
            if (left == null || right == null) return null;
            var solver = model.gameObject.AddComponent<RoaCreatureLegBend>();
            solver._player = player;
            solver._walk = player["walk"];
            solver._run = player["run"];
            solver._left = left;
            solver._right = right;
            solver._direction = hindPaws ? 0f : frontLegs ? -1f : 1f;
            return solver;
        }

        private void LateUpdate() => Apply();

        public void Apply()
        {
            if (_player == null || !_player.isActiveAndEnabled) return;
            if (_direction == 0f)
            {
                float run = Weight(_run);
                if (run <= 0f) return;
                LimitPawPitch(_left, run);
                LimitPawPitch(_right, run);
                return;
            }
            float weight = Mathf.Clamp01(Weight(_walk) + Weight(_run));
            if (weight <= 0f) return;
            Vector3 pole = transform.forward * _direction;
            Stabilize(_left, pole, weight);
            Stabilize(_right, pole, weight);
        }

        private static float Weight(AnimationState state) => state != null && state.enabled ? state.weight : 0f;

        private void LimitPawPitch(Transform paw, float weight)
        {
            // Rat hind paws have independent tracks. Between two 24 Hz keys
            // the toes can rotate through the floor before the paw lifts.
            // Local +Y points down the 102 mm paw, with a 6 mm pad.
            Vector3 toe = transform.InverseTransformDirection(paw.up);
            float pitch = Mathf.Atan2(-toe.y, toe.z);
            if (pitch <= 0f) return;
            float height = transform.InverseTransformPoint(paw.position).y;
            float limit = Mathf.Asin(Mathf.Clamp((height - .006f) / .102f, 0f, .98f));
            if (pitch > limit)
                paw.rotation = Quaternion.AngleAxis((limit - pitch) * Mathf.Rad2Deg * weight, transform.right) * paw.rotation;
        }

        private static void Stabilize(Transform foot, Vector3 pole, float weight)
        {
            Transform knee = foot.parent, hip = knee.parent;
            Vector3 origin = hip.position, end = foot.position;
            Vector3 axis = end - origin;
            Vector3 direction = Vector3.ProjectOnPlane(pole, axis);
            if (axis.sqrMagnitude < 1e-8f || direction.sqrMagnitude < 1e-6f) return;
            Vector3 thigh = knee.position - origin;
            Vector3 along = Vector3.Project(thigh, axis);
            Vector3 bend = thigh - along;
            if (weight < 1f)
                direction = Quaternion.AngleAxis(Vector3.SignedAngle(bend, direction, axis) * weight, axis) * bend;
            Vector3 target = along + direction.normalized * bend.magnitude;
            Quaternion footPose = foot.rotation;
            hip.rotation = Quaternion.FromToRotation(thigh, target) * hip.rotation;
            knee.rotation = Quaternion.FromToRotation(foot.position - knee.position, end - knee.position) * knee.rotation;
            foot.rotation = footPose;
        }
    }
}
