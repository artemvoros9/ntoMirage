using NUnit.Framework;
using UnityEngine;

namespace RadiationSimulation.Tests
{
    public sealed class RadiationMathTests
    {
        [Test]
        public void InverseSquare_UsesReferenceDistanceAtNearField()
        {
            Assert.That(RadiationMath.InverseSquare(4f, 0f, 2f), Is.EqualTo(4f).Within(1e-5f));
            Assert.That(RadiationMath.InverseSquare(4f, 4f, 2f), Is.EqualTo(1f).Within(1e-5f));
        }

        [Test]
        public void Transmission_ClampsNegativeInputs()
        {
            Assert.That(RadiationMath.Transmission(-1f, 2f, 3f), Is.EqualTo(1f).Within(1e-6f));
            Assert.That(RadiationMath.Transmission(1f, 2f, 0f), Is.EqualTo(1f).Within(1e-6f));
            Assert.That(RadiationMath.Transmission(1f, 1f, 1f), Is.EqualTo(Mathf.Exp(-1f)).Within(1e-6f));
        }

        [Test]
        public void DoseIncrement_ClampsInputsAndProtectsZeroSpeed()
        {
            Assert.That(RadiationMath.DoseIncrement(2f, 3f, 2f), Is.EqualTo(3f).Within(1e-6f));
            Assert.That(RadiationMath.DoseIncrement(-1f, 3f, 2f), Is.Zero);
            Assert.That(RadiationMath.DoseIncrement(1f, 1f, 0f), Is.EqualTo(1000f).Within(1e-3f));
        }

        [Test]
        public void Reflect_AndAdvanceMatchVectorGeometry()
        {
            Assert.That(RadiationMath.Reflect(new Vector3(1f, -2f, 0f), Vector3.up), Is.EqualTo(new Vector3(1f, 2f, 0f)));
            Assert.That(RadiationMath.Advance(Vector3.zero, Vector3.right, 2f), Is.EqualTo(new Vector3(2f, 0f, 0f)));
        }
    }
}
