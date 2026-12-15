using System.Collections;
using UnityEngine;
using UnityEngine.TestTools;
using CesiumForUnity;
using NUnit.Framework;
using UnityEngine.TestTools.Utils;
using Unity.Mathematics;
using System.Collections.Generic;

public class TestCesiumGlobeAnchor
{
    [Test]
    public void AddingGlobeAnchorImmediatelySyncsGlobePositionFromTransform()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(0.0f, 100.0f, 0.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        IEqualityComparer<double> epsilon8 = Comparers.Double(1e-8);
        Assert.That(anchor.longitudeLatitudeHeight.x, Is.EqualTo(-55.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.y, Is.EqualTo(55.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.z, Is.EqualTo(1100.0).Using(epsilon8));
    }

    [Test]
    public void SettingGlobeAnchorPositionUpdatesTransform()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(0.0f, 100.0f, 0.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        // Transform position should be unmodified by adding the globe anchor.
        Assert.That(goAnchored.transform.position.x, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.EqualTo(100.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));

        // Setting the globe anchor position should change the Transform position.
        anchor.longitudeLatitudeHeight = new double3(-56.0, 56.0, 2000.0);

        Assert.That(goAnchored.transform.position.x, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.Not.EqualTo(100.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
    }

    [UnityTest]
    public IEnumerator StartDoesNotClobberPreviouslySetPosition()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;

        IEqualityComparer<double> epsilon8 = Comparers.Double(1e-8);

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();
        anchor.longitudeLatitudeHeight = new double3(45.0, -45.0, 101.0);
        Assert.That(anchor.longitudeLatitudeHeight.x, Is.EqualTo(45.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.y, Is.EqualTo(-45.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.z, Is.EqualTo(101.0).Using(epsilon8));

        yield return null;

        Assert.That(anchor.longitudeLatitudeHeight.x, Is.EqualTo(45.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.y, Is.EqualTo(-45.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.z, Is.EqualTo(101.0).Using(epsilon8));
    }

    [Test]
    public void SettingPositionImmediatelyAfterAddingAnchorDoesAffectOrientation()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(100.0f, 200.0f, 300.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));

        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        // Move to the opposite side of the globe in terms of longitude.
        anchor.longitudeLatitudeHeight = new double3(125.0, 55.0, 1000.0);

        // The orientation should be affected because the globe anchor syncs immediately when it's created.
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.Not.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.Not.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.Not.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));
    }

    [UnityTest]
    public IEnumerator DoesNotChangeOrientationIfAdjustOrientationForGlobeWhenMovingIsFalse()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(100.0f, 200.0f, 300.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));

        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        // Move to the opposite side of the globe in terms of longitude.
        anchor.adjustOrientationForGlobeWhenMoving = false;
        anchor.longitudeLatitudeHeight = new double3(125.0, 55.0, 1000.0);

        // The orientation should not be affected because adjustOrientationForGlobeWhenMoving is disabled.
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));

        // The same should be true if we move by changing the Transform
        goAnchored.transform.position = new Vector3(-80000.0f, 300.0f, 30000.0f);

        yield return null;

        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));
    }

    [Test]
    public void DisabledGlobeAnchorAdjustsForNewGeoreferenceWhenEnabled()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(100.0f, 200.0f, 300.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));

        // Set the globe anchor to a known position on the globe.
        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        Assert.That(goAnchored.transform.position.x, Is.EqualTo(100.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.EqualTo(200.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.EqualTo(300.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));

        anchor.adjustOrientationForGlobeWhenMoving = false;
        anchor.longitudeLatitudeHeight = new double3(-56.0, 56.0, 1001.0);
        anchor.rotationEastUpNorth = quaternion.EulerYZX(0.0f, 0.0f, 0.0f);

        IEqualityComparer<double> epsilon8 = Comparers.Double(1e-8);
        Assert.That(anchor.longitudeLatitudeHeight.x, Is.EqualTo(-56.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.y, Is.EqualTo(56.0).Using(epsilon8));
        Assert.That(anchor.longitudeLatitudeHeight.z, Is.EqualTo(1001.0).Using(epsilon8));

        // The object should initially be away from the origin and have a non-zero rotation.
        Assert.That(goAnchored.transform.position.x, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));

        // Disable the game object and move the georeference
        goAnchored.SetActive(false);
        georeference.SetOriginLongitudeLatitudeHeight(-56.0, 56.0, 1001.0);

        // The disabled object should not move or rotate
        Assert.That(goAnchored.transform.position.x, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.Not.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));

        // But then when we enable the object, its position and orientation should be updated for the new georeference.
        goAnchored.SetActive(true);
        Assert.That(goAnchored.transform.position.x, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(0.0f).Using(FloatEqualityComparer.Instance));
    }

    [UnityTest]
    public IEnumerator SettingTransformPositionAlsoUpdatesOrientation()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.longitude = -55.0;
        georeference.latitude = 55.0;
        georeference.height = 1000.0;

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(100.0f, 200.0f, 300.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        Assert.That(goAnchored.transform.position.x, Is.EqualTo(100.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.EqualTo(200.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.EqualTo(300.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));

        // Modify the object's position via the Transform.
        goAnchored.transform.position = new Vector3(20000.0f, 3000.0f, -80000.0f);

        // The orientation should not immediately change, because the coroutine has to run first.
        Assert.That(goAnchored.transform.position.x, Is.EqualTo(20000.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.EqualTo(3000.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.EqualTo(-80000.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));

        yield return null;

        // After a tick, the orientation should be updated as well.
        Assert.That(goAnchored.transform.position.x, Is.EqualTo(20000.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.y, Is.EqualTo(3000.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.position.z, Is.EqualTo(-80000.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.x, Is.Not.EqualTo(10.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.y, Is.Not.EqualTo(20.0f).Using(FloatEqualityComparer.Instance));
        Assert.That(goAnchored.transform.rotation.eulerAngles.z, Is.Not.EqualTo(30.0f).Using(FloatEqualityComparer.Instance));
    }

    [Test]
    public void GivesCorrectResultsForDifferentEllipsoids()
    {
        IEqualityComparer<double3> epsilon6 = Comparers.Double3(1e-6, 1e-4);

        double3 positionLlh = new double3(-20, -10, 1000.0);

        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.ellipsoid = CesiumEllipsoid.WGS84;
        georeference.SetOriginLongitudeLatitudeHeight(positionLlh.x, positionLlh.y, positionLlh.z);

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(0, 0, 0), Quaternion.identity);

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();

        // Test WGS84 first
        double3 actualPosEcef = CesiumEllipsoid.WGS84.LongitudeLatitudeHeightToCenteredFixed(positionLlh);
        Assert.That(anchor.positionGlobeFixed, Is.EqualTo(actualPosEcef).Using(epsilon6));

        // Test with unit ellipsoid
        CesiumEllipsoid unitEllipsoid = ScriptableObject.CreateInstance<CesiumEllipsoid>();
        unitEllipsoid.SetRadii(new double3(1.0, 1.0, 1.0));
        georeference.ellipsoid = unitEllipsoid;
        georeference.SetOriginLongitudeLatitudeHeight(positionLlh.x, positionLlh.y, positionLlh.z);

        actualPosEcef = unitEllipsoid.LongitudeLatitudeHeightToCenteredFixed(positionLlh);
        goAnchored.transform.SetPositionAndRotation(new Vector3(0, 0, 0), Quaternion.identity);
        anchor.Sync();
        Assert.That(anchor.positionGlobeFixed, Is.EqualTo(actualPosEcef).Using(epsilon6));
    }

    [Test]
    public void CanChangePositionWhileDisabled()
    {
        IEqualityComparer<double3> epsilon6 = Comparers.Double3(1e-6, 1e-4);

        double3 positionLlh = new double3(-20, -10, 1000.0);

        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.ellipsoid = CesiumEllipsoid.WGS84;
        georeference.SetOriginLongitudeLatitudeHeight(positionLlh.x, positionLlh.y, positionLlh.z);

        GameObject goAnchored = new GameObject("Anchored");
        goAnchored.transform.parent = goGeoreference.transform;
        goAnchored.transform.SetPositionAndRotation(new Vector3(0, 0, 0), Quaternion.identity);
        goAnchored.SetActive(false);

        CesiumGlobeAnchor anchor = goAnchored.AddComponent<CesiumGlobeAnchor>();
        anchor.enabled = false;
        anchor.longitudeLatitudeHeight = new double3(1, 1, 1);
        Assert.That(anchor.longitudeLatitudeHeight, Is.EqualTo(new double3(1, 1, 1)).Using(epsilon6));
    }

    // Unity.Mathematics has no double-precision TRS constructor.
    private static double4x4 Trs(double3 t, quaternion r, double3 s)
    {
        double3x3 m = new double3x3(new float3x3(r));
        return new double4x4(
            new double4(m.c0 * s.x, 0.0),
            new double4(m.c1 * s.y, 0.0),
            new double4(m.c2 * s.z, 0.0),
            new double4(t, 1.0));
    }

    [Test]
    public void ComputeTranslationRotationScaleRebuildsTheMatrix()
    {
        var cases = new[]
        {
            (new double3(1.0e6, -2.5e6, 6.0e6), quaternion.Euler(0.3f, -1.2f, 2.7f), new double3(2.0, 2.0, 2.0)),
            (new double3(5.0, 6.0, 7.0), quaternion.Euler(3.0f, 0.1f, -0.4f), new double3(0.5, 3.0, 1.5)),
            // Mirrored: a negative determinant is reported as negative scale.
            (new double3(-3.0, 0.0, 9.0), quaternion.Euler(-2.0f, 1.0f, 0.2f), new double3(-1.0, -1.0, -1.0)),
        };
        foreach (var (t, r, s) in cases)
        {
            double4x4 matrix = Trs(t, r, s);
            CesiumGlobeAnchor.ComputeTranslationRotationScale(matrix, out double3 translation, out double4 rotation, out double3 scale);
            double4x4 rebuilt = Trs(translation, new quaternion((float4)rotation), scale);
            for (int c = 0; c < 4; ++c)
                for (int row = 0; row < 4; ++row)
                    Assert.That(rebuilt[c][row], Is.EqualTo(matrix[c][row]).Within(1e-5 * math.max(1.0, math.abs(matrix[c][row]))));
            // The inputs come from single-precision rotations, so they are only nearly orthonormal.
            Assert.That(math.length(rotation), Is.EqualTo(1.0).Within(1e-6));
        }
    }

    [Test]
    public void MovingTheOriginPlacesAnchorsLikeSettingTheirMatrix()
    {
        GameObject goGeoreference = new GameObject("Georeference");
        CesiumGeoreference georeference = goGeoreference.AddComponent<CesiumGeoreference>();
        georeference.SetOriginLongitudeLatitudeHeight(-105.0, 40.0, 1600.0);

        // One anchor that follows its Transform, and one configured like a tile primitive.
        var anchors = new List<CesiumGlobeAnchor>();
        foreach (bool tileLike in new[] { false, true })
        {
            GameObject go = new GameObject(tileLike ? "TileLike" : "Anchored");
            go.transform.parent = goGeoreference.transform;
            go.transform.SetPositionAndRotation(new Vector3(120.0f, 35.0f, -80.0f), Quaternion.Euler(10.0f, 20.0f, 30.0f));
            go.transform.localScale = new Vector3(1.5f, 2.0f, 0.5f);
            CesiumGlobeAnchor anchor = go.AddComponent<CesiumGlobeAnchor>();
            if (tileLike)
            {
                anchor.detectTransformChanges = false;
                anchor.adjustOrientationForGlobeWhenMoving = false;
            }
            anchors.Add(anchor);
        }

        // Moving the origin re-places existing anchors from their unchanged matrices.
        georeference.SetOriginLongitudeLatitudeHeight(-104.99, 40.01, 1650.0);

        foreach (CesiumGlobeAnchor anchor in anchors)
        {
            // The reference goes through the native placement path.
            GameObject goReference = new GameObject("Reference");
            goReference.transform.parent = goGeoreference.transform;
            CesiumGlobeAnchor reference = goReference.AddComponent<CesiumGlobeAnchor>();
            reference.adjustOrientationForGlobeWhenMoving = false;
            reference.localToGlobeFixedMatrix = anchor.localToGlobeFixedMatrix;

            Transform actual = anchor.transform, expected = goReference.transform;
            Assert.That(actual.localPosition, Is.EqualTo(expected.localPosition).Using(Vector3EqualityComparer.Instance));
            Assert.That(actual.localScale, Is.EqualTo(expected.localScale).Using(Vector3EqualityComparer.Instance));
            Assert.That(Quaternion.Angle(actual.localRotation, expected.localRotation), Is.LessThan(1e-3f));
        }
    }
}
