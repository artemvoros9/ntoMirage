using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    public enum RadiationMagnetPolarity { Attract, Repel }

    public enum RadiationMagnetMode
    {
        /// <summary>Сила Лоренца (поворот скорости вокруг локальной оси Y полюсов).</summary>
        Lorentz = 0,
        /// <summary>Физические полюса: каждый полюс радиально отталкивает одноимённые заряды и притягивает разноимённые со всех сторон.</summary>
        Polar = 1,
        /// <summary>Однополярный режим: весь магнит со всех сторон только притягивает или только отталкивает заряженные частицы.</summary>
        Unipolar = 2
    }

    /// <summary>Суммарное воздействие активных магнитов на частицу: угловая скорость (Лоренц) и линейное ускорение (радиальные режимы).</summary>
    public readonly struct RadiationMagnetEffect
    {
        public static readonly RadiationMagnetEffect Zero = default;

        public readonly Vector3 AngularVelocity;
        public readonly Vector3 LinearAcceleration;

        public RadiationMagnetEffect(Vector3 angularVelocity, Vector3 linearAcceleration)
        {
            AngularVelocity = angularVelocity;
            LinearAcceleration = linearAcceleration;
        }

        public static RadiationMagnetEffect operator +(RadiationMagnetEffect a, RadiationMagnetEffect b) =>
            new RadiationMagnetEffect(a.AngularVelocity + b.AngularVelocity, a.LinearAcceleration + b.LinearAcceleration);
    }

    public sealed class RadiationMagnet : MonoBehaviour, IInspectable, IMovementTargetProvider
    {
        [System.Serializable]
        public sealed class FieldSource
        {
            [Tooltip("Точка и направление локальной оси Y, задающие полюс поля.")]
            public Transform origin;
            [Tooltip("Attract = отрицательный полюс (−, синий); Repel = положительный полюс (+, красный).")]
            public RadiationMagnetPolarity polarity = RadiationMagnetPolarity.Attract;
        }

        private interface IMagnetFieldBehavior
        {
            RadiationMagnetEffect EvaluateSource(
                RadiationMagnet magnet,
                Transform origin,
                RadiationMagnetPolarity sourcePolarity,
                Vector3 position,
                Vector3 velocity,
                float chargeToMass,
                float referenceSpeed);

            void FlipPolarity(RadiationMagnet magnet);
            string GetPolarityButtonLabel(RadiationMagnet magnet);
            string GetSummarySuffix(RadiationMagnet magnet);
            void DrawSourceGizmo(RadiationMagnet magnet, Transform origin, RadiationMagnetPolarity sourcePolarity);
        }

        private sealed class LorentzFieldBehavior : IMagnetFieldBehavior
        {
            public RadiationMagnetEffect EvaluateSource(
                RadiationMagnet magnet,
                Transform origin,
                RadiationMagnetPolarity sourcePolarity,
                Vector3 position,
                Vector3 velocity,
                float chargeToMass,
                float referenceSpeed)
            {
                if (!magnet.TryEvaluateFieldStrength(origin, position, out _, out _, out float field))
                    return RadiationMagnetEffect.Zero;

                float sign = sourcePolarity == RadiationMagnetPolarity.Attract ? 1f : -1f;
                Vector3 omega = chargeToMass * sign * field * origin.up;
                if (magnet.maxAcceleration > 0f && velocity.sqrMagnitude > 1e-12f)
                    omega = Vector3.ClampMagnitude(omega, magnet.maxAcceleration / velocity.magnitude);
                return new RadiationMagnetEffect(omega, Vector3.zero);
            }

            public void FlipPolarity(RadiationMagnet magnet)
            {
                magnet.ToggleAllPolarities();
                magnet.RotatePolarity180();
            }
            public string GetPolarityButtonLabel(RadiationMagnet magnet) => "Поменять полярность";
            public string GetSummarySuffix(RadiationMagnet magnet) => "";

            public void DrawSourceGizmo(RadiationMagnet magnet, Transform origin, RadiationMagnetPolarity sourcePolarity)
            {
                Gizmos.color = GizmoColorFor(sourcePolarity);
                Gizmos.DrawWireSphere(origin.position, magnet.radius);
                Gizmos.DrawLine(origin.position, origin.position + origin.up * .5f);
            }
        }

        private sealed class PolarFieldBehavior : IMagnetFieldBehavior
        {
            public RadiationMagnetEffect EvaluateSource(
                RadiationMagnet magnet,
                Transform origin,
                RadiationMagnetPolarity sourcePolarity,
                Vector3 position,
                Vector3 velocity,
                float chargeToMass,
                float referenceSpeed)
            {
                if (!magnet.TryEvaluateFieldStrength(origin, position, out Vector3 delta, out float distance, out float field))
                    return RadiationMagnetEffect.Zero;
                if (distance < 1e-6f) return RadiationMagnetEffect.Zero;

                // Repel (+1, красный) — положительный полюс, Attract (−1, синий) — отрицательный полюс.
                // Одноимённые заряды (poleCharge * chargeToMass > 0) отталкиваются вдоль +delta,
                // разноимённые (poleCharge * chargeToMass < 0) притягиваются вдоль −delta со всех сторон.
                float poleCharge = sourcePolarity == RadiationMagnetPolarity.Repel ? 1f : -1f;
                Vector3 outward = delta / distance;
                Vector3 acceleration = outward * (poleCharge * chargeToMass * field * referenceSpeed);
                if (magnet.maxAcceleration > 0f)
                    acceleration = Vector3.ClampMagnitude(acceleration, magnet.maxAcceleration);
                return new RadiationMagnetEffect(Vector3.zero, acceleration);
            }

            public void FlipPolarity(RadiationMagnet magnet)
            {
                magnet.ToggleAllPolarities();
                magnet.RotatePolarity180();
            }

            public string GetPolarityButtonLabel(RadiationMagnet magnet) => "Поменять полярность";
            public string GetSummarySuffix(RadiationMagnet magnet) => "";

            public void DrawSourceGizmo(RadiationMagnet magnet, Transform origin, RadiationMagnetPolarity sourcePolarity)
            {
                Gizmos.color = GizmoColorFor(sourcePolarity);
                Gizmos.DrawWireSphere(origin.position, magnet.radius);
            }
        }

        private sealed class UnipolarFieldBehavior : IMagnetFieldBehavior
        {
            public RadiationMagnetEffect EvaluateSource(
                RadiationMagnet magnet,
                Transform origin,
                RadiationMagnetPolarity sourcePolarity,
                Vector3 position,
                Vector3 velocity,
                float chargeToMass,
                float referenceSpeed)
            {
                if (!magnet.TryEvaluateFieldStrength(origin, position, out Vector3 delta, out float distance, out float field))
                    return RadiationMagnetEffect.Zero;
                if (distance < 1e-6f) return RadiationMagnetEffect.Zero;

                // Единая полярность magnet.polarity для всего магнита со всех сторон:
                // Attract — только притягивает (−delta), Repel — только отталкивает (+delta).
                float radialSign = magnet.polarity == RadiationMagnetPolarity.Attract ? -1f : 1f;
                Vector3 outward = delta / distance;
                // Alpha and beta have opposite charges and must respond in opposite directions.
                Vector3 acceleration = outward * (radialSign * chargeToMass * field * referenceSpeed);
                if (magnet.maxAcceleration > 0f)
                    acceleration = Vector3.ClampMagnitude(acceleration, magnet.maxAcceleration);
                return new RadiationMagnetEffect(Vector3.zero, acceleration);
            }

            public void FlipPolarity(RadiationMagnet magnet)
            {
                magnet.ToggleAllPolarities();
                magnet.RotatePolarity180();
            }

            public string GetPolarityButtonLabel(RadiationMagnet magnet) => "Поменять полярность";

            public string GetSummarySuffix(RadiationMagnet magnet) =>
                magnet.polarity == RadiationMagnetPolarity.Attract ? " · притяжение" : " · отталкивание";

            public void DrawSourceGizmo(RadiationMagnet magnet, Transform origin, RadiationMagnetPolarity sourcePolarity)
            {
                Gizmos.color = GizmoColorFor(magnet.polarity);
                Gizmos.DrawWireSphere(origin.position, magnet.radius);
            }
        }

        private static readonly IMagnetFieldBehavior LorentzBehavior = new LorentzFieldBehavior();
        private static readonly IMagnetFieldBehavior PolarBehavior = new PolarFieldBehavior();
        private static readonly IMagnetFieldBehavior UnipolarBehavior = new UnipolarFieldBehavior();
        private static readonly List<RadiationMagnet> ActiveMagnets = new();

        [Tooltip("Системный режим работы магнита (только в Inspector): Unipolar — однополярное притяжение/отталкивание; Polar — физические полюса (+/−); Lorentz — исходный режим силы Лоренца.")]
        [SerializeField] private RadiationMagnetMode mode = RadiationMagnetMode.Unipolar;
        [Tooltip("Необязательно: объект, который должен перемещаться при выборе магнита. Если не задан, используется корень модели.")]
        [SerializeField] private Transform movementTarget;
        [Tooltip("Дополнительные точки полюсов. Пустой массив использует Transform этого компонента и общую полярность.")]
        [SerializeField] private FieldSource[] fieldSources = System.Array.Empty<FieldSource>();
        [Tooltip("Attract = притяжение / отрицательный полюс (−, синий); Repel = отталкивание / положительный полюс (+, красный).")]
        [SerializeField] private RadiationMagnetPolarity polarity = RadiationMagnetPolarity.Attract;
        [SerializeField, Min(0.01f)] private float radius = 3f;
        [SerializeField, Min(0f)] private float strength = 8f;
        [SerializeField, Range(0.1f, 4f)] private float falloff = 2f;
        [SerializeField, Min(0f)] private float maxAcceleration = 100f;
        [SerializeField, Min(0f)] private float maxParticleSpeed = 50f;
        [SerializeField] private bool affectParticlesOutsideRadius;

        private IMagnetFieldBehavior Behavior => mode switch
        {
            RadiationMagnetMode.Lorentz => LorentzBehavior,
            RadiationMagnetMode.Polar => PolarBehavior,
            _ => UnipolarBehavior
        };

        public RadiationMagnetMode Mode => mode;
        public float Radius => radius;
        public float Strength => strength;
        public RadiationMagnetPolarity Polarity => polarity;
        public float Falloff => falloff;
        public float MaxAcceleration => maxAcceleration;
        public float MaxParticleSpeed => maxParticleSpeed;
        public bool AffectParticlesOutsideRadius => affectParticlesOutsideRadius;
        public Transform MovementTarget => movementTarget != null ? movementTarget : transform.root;

        public void SetMode(RadiationMagnetMode newMode) => mode = newMode;

        public void Configure(float newRadius, float newStrength, RadiationMagnetPolarity newPolarity)
        {
            radius = Mathf.Max(.01f, newRadius);
            strength = Mathf.Max(0f, newStrength);
            polarity = newPolarity;
        }

        public void ConfigureProperties(float newRadius, float newStrength, float newFalloff, RadiationMagnetPolarity newPolarity, bool outsideRadius)
        {
            radius = Mathf.Max(.01f, newRadius);
            strength = Mathf.Max(0f, newStrength);
            falloff = Mathf.Clamp(newFalloff, .1f, 4f);
            polarity = newPolarity;
            affectParticlesOutsideRadius = outsideRadius;
        }

        public void ConfigureLimits(float acceleration, float particleSpeed)
        {
            maxAcceleration = Mathf.Max(0f, acceleration);
            maxParticleSpeed = Mathf.Max(0f, particleSpeed);
        }

        private void OnEnable()
        {
            if (!ActiveMagnets.Contains(this))
            {
                ActiveMagnets.Add(this);
            }
        }

        private void OnDisable()
        {
            ActiveMagnets.Remove(this);
        }

        public static RadiationMagnetEffect EvaluateField(Vector3 position, Vector3 velocity, RadiationParticle particle)
        {
            if (particle == null || particle.ParticleType == RadiationParticleType.Gamma)
                return RadiationMagnetEffect.Zero;
            float chargeToMass = particle.ChargeToMass;
            if (chargeToMass == 0f || ActiveMagnets.Count == 0) return RadiationMagnetEffect.Zero;

            float referenceSpeed = particle.Source != null
                ? Mathf.Max(1f, particle.Source.ParticleSpeed)
                : Mathf.Max(1f, velocity.magnitude);

            RadiationMagnetEffect total = RadiationMagnetEffect.Zero;
            for (int i = ActiveMagnets.Count - 1; i >= 0; i--)
            {
                RadiationMagnet m = ActiveMagnets[i];
                if (m == null || !m.isActiveAndEnabled)
                {
                    ActiveMagnets.RemoveAt(i);
                    continue;
                }
                if (m.strength <= 0f) continue;

                IMagnetFieldBehavior behavior = m.Behavior;
                if (m.fieldSources == null || m.fieldSources.Length == 0)
                {
                    total += behavior.EvaluateSource(m, m.transform, m.polarity, position, velocity, chargeToMass, referenceSpeed);
                    continue;
                }

                foreach (FieldSource source in m.fieldSources)
                {
                    if (source == null || source.origin == null) continue;
                    total += behavior.EvaluateSource(m, source.origin, source.polarity, position, velocity, chargeToMass, referenceSpeed);
                }
            }
            return total;
        }

        public static Vector3 EvaluateAngularVelocity(Vector3 position, Vector3 velocity, RadiationParticle particle) =>
            EvaluateField(position, velocity, particle).AngularVelocity;

        public static Vector3 EvaluateLinearAcceleration(Vector3 position, Vector3 velocity, RadiationParticle particle) =>
            EvaluateField(position, velocity, particle).LinearAcceleration;

        public static Vector3 EvaluateAcceleration(Vector3 position, Vector3 velocity, RadiationParticle particle)
        {
            RadiationMagnetEffect effect = EvaluateField(position, velocity, particle);
            return Vector3.Cross(velocity, effect.AngularVelocity) + effect.LinearAcceleration;
        }

        public static float GetMaximumParticleSpeed()
        {
            float max = float.PositiveInfinity;
            for (int i = 0; i < ActiveMagnets.Count; i++)
                if (ActiveMagnets[i] != null && ActiveMagnets[i].isActiveAndEnabled)
                    max = Mathf.Min(max, ActiveMagnets[i].maxParticleSpeed);
            return max;
        }

        private bool TryEvaluateFieldStrength(Transform origin, Vector3 position, out Vector3 delta, out float distance, out float field)
        {
            delta = position - origin.position;
            float distSq = delta.sqrMagnitude;
            field = strength;
            if (!affectParticlesOutsideRadius)
            {
                if (distSq >= radius * radius)
                {
                    distance = 0f;
                    field = 0f;
                    return false;
                }
                distance = Mathf.Sqrt(distSq);
                field *= Mathf.Pow(Mathf.Clamp01(1f - distance / radius), falloff);
                return true;
            }
            distance = Mathf.Sqrt(distSq);
            return true;
        }

        private void RotatePolarity180()
        {
            Vector3 localAngles = transform.localEulerAngles;
            localAngles.x = Mathf.Repeat(localAngles.x + 180f, 360f);
            transform.localEulerAngles = localAngles;
        }

        private void ToggleAllPolarities()
        {
            polarity = polarity == RadiationMagnetPolarity.Attract
                ? RadiationMagnetPolarity.Repel
                : RadiationMagnetPolarity.Attract;
            if (fieldSources == null) return;
            foreach (FieldSource source in fieldSources)
            {
                if (source == null) continue;
                source.polarity = source.polarity == RadiationMagnetPolarity.Attract
                    ? RadiationMagnetPolarity.Repel
                    : RadiationMagnetPolarity.Attract;
            }
        }

        private static Color GizmoColorFor(RadiationMagnetPolarity sourcePolarity) =>
            sourcePolarity == RadiationMagnetPolarity.Attract
                ? new Color(.1f, .4f, 1f, .3f)
                : new Color(1f, .15f, .1f, .3f);

        public string InspectorTitle => "Магнит";
        public string InspectorSummary =>
            $"Поле {strength:0.00} · радиус {radius:0.00}{Behavior.GetSummarySuffix(this)}" + (enabled ? "" : " · выключен");
        public int InspectorOrder => 3;
        public InspectableRole SelectionRole => InspectableRole.ModelPart;
        public bool CanBeSelected => true;

        public void DescribeProperties(List<InspectField> fields)
        {
            fields.Add(InspectField.Toggle(1, "Влияние на частицы", enabled, ""));
            fields.Add(InspectField.Slider(2, "Радиус", radius, .01f, 20f, "0.00", ""));
            fields.Add(InspectField.Slider(3, "Сила поля", strength, 0f, 80f, "0.00", ""));
            fields.Add(InspectField.Slider(5, "Спад поля", falloff, .1f, 4f, "0.00", ""));
            fields.Add(InspectField.Slider(6, "Предел ускорения", maxAcceleration, 0f, 200f, "0.0", "0: без ограничения."));
            fields.Add(InspectField.Toggle(7, "Поле вне радиуса", affectParticlesOutsideRadius, ""));
            fields.Add(InspectField.Button(8, Behavior.GetPolarityButtonLabel(this)));
        }

        public void ApplyProperties(in InspectData data)
        {
            switch (data.PropertyId)
            {
                case 1: enabled = data.AsBool; break;
                case 2: radius = Mathf.Max(.01f, data.Value); break;
                case 3: strength = Mathf.Max(0f, data.Value); break;
                case 5: falloff = Mathf.Clamp(data.Value, .1f, 4f); break;
                case 6: maxAcceleration = Mathf.Max(0f, data.Value); break;
                case 7: affectParticlesOutsideRadius = data.AsBool; break;
                case 8: Behavior.FlipPolarity(this); break;
            }
        }

        private void OnValidate()
        {
            radius = Mathf.Max(.01f, radius);
            strength = Mathf.Max(0f, strength);
            maxAcceleration = Mathf.Max(0f, maxAcceleration);
            maxParticleSpeed = Mathf.Max(0f, maxParticleSpeed);
            falloff = Mathf.Clamp(falloff, .1f, 4f);
        }

        private void OnDrawGizmosSelected()
        {
            IMagnetFieldBehavior behavior = Behavior;
            if (fieldSources == null || fieldSources.Length == 0)
            {
                behavior.DrawSourceGizmo(this, transform, polarity);
                return;
            }
            foreach (FieldSource source in fieldSources)
                if (source != null && source.origin != null)
                    behavior.DrawSourceGizmo(this, source.origin, source.polarity);
        }
    }
}
