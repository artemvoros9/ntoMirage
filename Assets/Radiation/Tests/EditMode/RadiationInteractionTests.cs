using NUnit.Framework;
using UnityEngine;

namespace RadiationSimulation.Tests
{
    public sealed class RadiationInteractionTests
    {
        [Test]
        public void AttenuatingBarrier_ReturnsBeerLambertTransmission()
        {
            var go = new GameObject("barrier-test");
            try
            {
                var barrier = go.AddComponent<AttenuatingRadiationBarrier>();
                barrier.density = 2f;
                barrier.attenuationCoefficient = 0.5f;
                Assert.That(barrier.GetTransmission(3f), Is.EqualTo(Mathf.Exp(-3f)).Within(1e-6f));
                barrier.opaque = true;
                var result = barrier.ProcessRadiation(null, default);
                Assert.That(result.DestroyParticle, Is.True);
                Assert.That(result.IntensityMultiplier, Is.Zero);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void Mirror_ClampsReflectivityAndReflects()
        {
            var go = new GameObject("mirror-test");
            try
            {
                var mirror = go.AddComponent<RadiationMirror>();
                mirror.reflectivity = 2f;
                var result = mirror.ProcessRadiation(null, default);
                Assert.That(result.Reflected, Is.True);
                Assert.That(result.IntensityMultiplier, Is.EqualTo(1f));
                mirror.reflectivity = 0f;
                result = mirror.ProcessRadiation(null, default);
                Assert.That(result.DestroyParticle, Is.True);
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
