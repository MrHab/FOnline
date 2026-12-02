#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Integer = System.Numerics.BigInteger;

namespace RealmOfAshes.EditorTools
{
    /// <summary>Pure CPU arithmetic probe; no Mesh, scene, asset, bundle, rendering or process ownership.</summary>
    public static class RoaPreparedMapBoundsArithmeticProbe
    {
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Prepared bounds probe: " + message); }
        // Exact dyadic integer, in units2^-1074. The independent oracle never
        // adds rounded doubles to decide whether a mathematical C +/- E contains a point.
        static Integer Exact(double value)
        {
            Need(!double.IsNaN(value) && !double.IsInfinity(value), "oracle requires a finite value");
            ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
            int exponent = (int)((bits >> 52) & 2047); ulong fraction = bits & 0x000fffffffffffffUL;
            Integer result = new Integer(exponent == 0 ? fraction : fraction | 0x0010000000000000UL);
            if (exponent != 0) result <<= exponent - 1;
            return (bits >> 63) == 0 ? result : -result;
        }
        static Integer Transformed(Vector3 point, Matrix4x4 frame, int axis)
        {
            // Each Float32*Float32 product is exact in Float64 (<=48 bits).
            // Sum all four terms as exact integers, independently of the production interval sum.
            return Exact((double)frame[axis, 0] * point.x) + Exact((double)frame[axis, 1] * point.y)
                + Exact((double)frame[axis, 2] * point.z) + Exact(frame[axis, 3]);
        }
        static int Verify(string name, Vector3[] points, Matrix4x4 frame, JArray rows)
        {
            var bounds = RoaWorldMapPreparedArchitectureAuthoring.PreparedBoundsForProbe(points, frame, out var interval);
            Need(bounds.Length == 6 && interval.Length == 6, "unexpected encoding shape");
            var all = new List<Vector3>(points); Vector3 min = points[0], max = points[0];
            foreach (var point in points)
                for (int axis = 0; axis < 3; axis++) { min[axis] = Math.Min(min[axis], point[axis]); max[axis] = Math.Max(max[axis], point[axis]); }
            for (int corner = 0; corner < 8; corner++)
                all.Add(new Vector3((corner & 1) == 0 ? min.x : max.x, (corner & 2) == 0 ? min.y : max.y, (corner & 4) == 0 ? min.z : max.z));
            for (int axis = 0; axis < 3; axis++)
            {
                Need(!float.IsInfinity(2f * bounds[axis + 3]) && bounds[axis + 3] >= 0, "size is not a finite Float32");
                Integer lower = Exact(bounds[axis]) - Exact(bounds[axis + 3]), upper = Exact(bounds[axis]) + Exact(bounds[axis + 3]);
                Need(lower <= Exact(interval[axis]) && upper >= Exact(interval[axis + 3]), name + ": encoded floats omit outward interval");
                foreach (var point in all)
                {
                    Integer actual = Transformed(point, frame, axis);
                    Need(Exact(interval[axis]) <= actual && Exact(interval[axis + 3]) >= actual, name + ": interval omits exact transformed point");
                    Need(lower <= actual && upper >= actual, name + ": encoded bounds omit exact transformed point");
                }
            }
            rows.Add(new JObject { ["name"] = name, ["status"] = "PASS", ["actualInputPoints"] = points.Length,
                ["independentExactCornerAndPointChecks"] = all.Count * 3, ["encodedBounds"] = new JArray(bounds),
                ["outwardIntervals"] = new JArray(interval) });
            return all.Count * 3;
        }
        static void Reject(string name, Vector3[] points, Matrix4x4 frame, string message, JArray rows)
        {
            bool rejected = false;
            try { RoaWorldMapPreparedArchitectureAuthoring.PreparedBoundsForProbe(points, frame, out _); }
            catch (InvalidOperationException error)
            { Need(error.Message.Contains(message), name + ": wrong rejection reason: " + error.Message); rejected = true; }
            Need(rejected, name + ": invalid input was accepted");
            rows.Add(new JObject { ["name"] = name, ["status"] = "PASS", ["expectedRejection"] = message });
        }
        public static JObject Verify()
        {
            var rows = new JArray(); int checks = 0;
            float first = 10000f, next = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(first) + 1);
            float oldCenter = (first + next) * .5f, oldExtent = (next - first) * .5f + .00002f * .5f;
            // The contract is the serialized Float32 centre/extents. Mono may retain
            // wider intermediates in locals; force the actual Float32 storage first.
            var oldStoredBounds = new[] { oldCenter, oldExtent };
            Need(Exact(oldStoredBounds[0]) + Exact(oldStoredBounds[1]) < Exact(next), "concrete stored Float32 halfULP bug witness disappeared");
            checks += Verify("positive10000-halfULP", new[] { new Vector3(first, first, first), new Vector3(next, next, next) }, Matrix4x4.identity, rows);
            checks += Verify("negative10000-halfULP", new[] { new Vector3(-next, -next, -next), new Vector3(-first, -first, -first) }, Matrix4x4.identity, rows);
            var points = new[] { new Vector3(-17.125f, 2.25f, -31.5f), new Vector3(53.875f, -8.5f, 11.25f), new Vector3(.125f, 19.75f, -.5f) };
            checks += Verify("rotated-nonuniform-reflection", points,
                Matrix4x4.TRS(new Vector3(1250, -321, -5000), Quaternion.Euler(17, 38, -11), new Vector3(2, .125f, -3)), rows);
            checks += Verify("degenerate-axis", new[] { new Vector3(3, -5, 1), new Vector3(7, -5, 9) }, Matrix4x4.identity, rows);
            var cancel = Matrix4x4.identity; cancel.m01 = 1; cancel.m03 = -33554432;
            checks += Verify("large-cancellation", new[] { new Vector3(16777216, 16777216, -1), new Vector3(16777218, 16777216, 1) }, cancel, rows);
            checks += Verify("subnormal-coordinates", new[] { new Vector3(-float.Epsilon, 0, float.Epsilon), Vector3.zero }, Matrix4x4.identity, rows);
            Reject("nonfinite-position", new[] { new Vector3(float.NaN, 0, 0) }, Matrix4x4.identity, "nonfinite position", rows);
            var invalid = Matrix4x4.identity; invalid.m12 = float.PositiveInfinity;
            Reject("nonfinite-frame", points, invalid, "nonfinite prepared-bounds frame", rows);
            var perspective = Matrix4x4.identity; perspective.m30 = .125f;
            Reject("nonaffine-frame", points, perspective, "not affine", rows);
            Reject("float32-size-overflow", new[] { new Vector3(-float.MaxValue, 0, 0), new Vector3(float.MaxValue, 0, 0) }, Matrix4x4.identity, "size overflows Float32", rows);
            Need(rows.Count == 10 && checks > 0, "focused arithmetic coverage incomplete");
            return new JObject { ["schema"] = "roa.preparedBoundsArithmeticProbe.v1", ["status"] = "PASS_PREPARED_BOUNDS_ARITHMETIC_ONLY",
                ["cases"] = rows, ["exactDyadicCoordinateChecks"] = checks, ["oldHalfUlpBugWitnessVerified"] = true,
                ["assetsWritten"] = 0, ["sourceMeshesLoaded"] = 0, ["geometryOrMaterialOrTrsChanged"] = false,
                ["renderedPixelOrNativeBundleOrProductionBoundsAccepted"] = false,
                ["limits"] = "Pure Float32-source/Float64-interval CPU arithmetic only. No GPU rounding, native render bounds, actual publication geometry, camera/frustum, browser/FPS or whole-map acceptance." };
        }
    }
}
#endif
