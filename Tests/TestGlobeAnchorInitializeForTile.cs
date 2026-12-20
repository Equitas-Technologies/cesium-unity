using CesiumForUnity;
using NUnit.Framework;
using System.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

// Tile primitives set up their anchor with InitializeForTile. It must place them
// exactly where the public properties would.
public class TestGlobeAnchorInitializeForTile
{
    private static double4x4 Trs(double3 translation, quaternion rotation, double3 scale)
    {
        float3x3 r = new float3x3(rotation);
        return new double4x4(
            new double4(new double3(r.c0) * scale.x, 0.0),
            new double4(new double3(r.c1) * scale.y, 0.0),
            new double4(new double3(r.c2) * scale.z, 0.0),
            new double4(translation, 1.0));
    }

    private static void AssertClose(Vector3 expected, Vector3 actual)
    {
        float step = Mathf.Max(1e-6f, expected.magnitude * 1.2e-7f);
        Assert.LessOrEqual((expected - actual).magnitude, step, $"{expected:F6} vs {actual:F6}");
    }

    [UnityTest]
    public IEnumerator MatchesThePublicProperties()
    {
        var root = new GameObject("Georeference");
        try
        {
            var georeference = root.AddComponent<CesiumGeoreference>();
            georeference.SetOriginLongitudeLatitudeHeight(-80.3421, 33.9217, 60.0);
            var tile = new GameObject("Tile");
            tile.transform.SetParent(root.transform, false);
            tile.SetActive(false);

            var east = CesiumWgs84Ellipsoid.LongitudeLatitudeHeightToEarthCenteredEarthFixed(
                new double3(-80.3409, 33.92095, 75.0));
            double4x4[] matrices =
            {
                double4x4.identity,
                Trs(east, quaternion.EulerXYZ(0.3f, -1.1f, 0.7f), new double3(1.0)),
                Trs(east, quaternion.identity, new double3(1.0, 2.0, 0.5)),
            };

            foreach (double4x4 matrix in matrices)
            {
                var expected = new GameObject("Properties").AddComponent<CesiumGlobeAnchor>();
                expected.transform.SetParent(tile.transform, false);
                expected.detectTransformChanges = false;
                expected.adjustOrientationForGlobeWhenMoving = false;
                expected.localToGlobeFixedMatrix = matrix;

                var actual = new GameObject("InitializeForTile").AddComponent<CesiumGlobeAnchor>();
                actual.transform.SetParent(tile.transform, false);
                actual.InitializeForTile(matrix, georeference);

                Assert.IsFalse(actual.detectTransformChanges);
                Assert.IsFalse(actual.adjustOrientationForGlobeWhenMoving);
                Assert.AreEqual(expected.localToGlobeFixedMatrix, actual.localToGlobeFixedMatrix);
                // C# and Cesium Native round the same double math differently, by at most
                // one float step of the result (half a meter at the Earth's radius).
                AssertClose(expected.transform.localPosition, actual.transform.localPosition);
                Assert.Less(Quaternion.Angle(expected.transform.localRotation, actual.transform.localRotation), 1e-3f);
                AssertClose(expected.transform.localScale, actual.transform.localScale);
            }

            // Shown, the anchors follow the origin like any other.
            tile.SetActive(true);
            yield return null;
            georeference.SetOriginLongitudeLatitudeHeight(-80.34, 33.92, 10.0);
            var anchors = tile.GetComponentsInChildren<CesiumGlobeAnchor>();
            for (int i = 0; i < anchors.Length; i += 2)
            {
                AssertClose(anchors[i].transform.localPosition, anchors[i + 1].transform.localPosition);
                Assert.Less(Quaternion.Angle(anchors[i].transform.localRotation, anchors[i + 1].transform.localRotation), 1e-3f);
            }
        }
        finally
        {
            Object.Destroy(root);
        }
    }
}
