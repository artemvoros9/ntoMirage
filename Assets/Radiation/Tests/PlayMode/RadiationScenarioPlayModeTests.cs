using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace RadiationSimulation.Tests
{
    public sealed class RadiationScenarioPlayModeTests
    {
        [UnityTest]
        public IEnumerator SourceConfiguration_ClampsRuntimeValues()
        {
            var go = new GameObject("source-test");
            try
            {
                var source = go.AddComponent<RadiationSource>();
                source.ConfigureRuntime(-5f, 0f, -1f, 2f, -3f, 250f, RadiationFlowShape.Cone);
                yield return null;
                Assert.That(source.EmissionRate, Is.Zero);
                Assert.That(source.ParticleSpeed, Is.EqualTo(0.01f).Within(1e-6f));
                Assert.That(source.Lifetime, Is.EqualTo(0.01f).Within(1e-6f));
                Assert.That(source.LifetimeVariation, Is.EqualTo(1f));
                Assert.That(source.InitialIntensity, Is.Zero);
                Assert.That(source.ConeAngle, Is.EqualTo(180f));
            }
            finally { Object.Destroy(go); }
        }

        [UnityTest]
        public IEnumerator SourceBurstWithoutPrefab_IsSafe()
        {
            var go = new GameObject("source-empty");
            try
            {
                var source = go.AddComponent<RadiationSource>();
                yield return null;
                Assert.That(source.EmitBurst(10), Is.Zero);
                Assert.That(source.ActiveParticleCount, Is.Zero);
            }
            finally { Object.Destroy(go); }
        }
    }
}
