using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    
    public enum RadiationMagnetPolarity { Attract, Repel }

    public enum RadiationMagnetMode
    {
        Lorentz,
        Unipolar
    }

    
    public sealed class RadiationMagnet : MonoBehaviour, IInspectable, IMovementTargetProvider
    {
        [System.Serializable]
        public sealed class FieldSource
        {
            [Tooltip("Точка и направление локальной оси Y, задающие источник поля.")]
            public Transform origin;
            public RadiationMagnetPolarity polarity = RadiationMagnetPolarity.Attract;
        }

        private static readonly List<RadiationMagnet> ActiveMagnets = new();
        [Tooltip("Системный режим работы магнита (только в Inspector): Lorentz — текущий режим силы Лоренца; Unipolar — однополярное притяжение или отталкивание со всех сторон.")]
        [SerializeField] private RadiationMagnetMode mode = RadiationMagnetMode.Lorentz;
        [Tooltip("Необязательно: объект, который должен перемещаться при выборе магнита. Если не задан, используется корень модели.")]
        [SerializeField] private Transform movementTarget;
        [Tooltip("Дополнительные точки поля. Пустой массив сохраняет прежнее поведение: используется Transform этого компонента и общая полярность.")]
        [SerializeField] private FieldSource[] fieldSources = System.Array.Empty<FieldSource>();
        [SerializeField] private RadiationMagnetPolarity polarity = RadiationMagnetPolarity.Attract;
        [SerializeField, Min(0.01f)] private float radius = 3f;
        [SerializeField, Min(0f)] private float strength = 8f;
        [SerializeField, Range(0.1f, 4f)] private float falloff = 2f;
        [SerializeField, Min(0f)] private float maxAcceleration = 100f;
        [SerializeField, Min(0f)] private float maxParticleSpeed = 50f;
        [SerializeField] private bool affectParticlesOutsideRadius;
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

        
        public static Vector3 EvaluateAngularVelocity(Vector3 position, Vector3 velocity, RadiationParticle particle)
        {
            if (particle == null) return Vector3.zero;
            
            
            float chargeToMass = particle.ChargeToMass;
            if (chargeToMass == 0f || ActiveMagnets.Count == 0) return Vector3.zero;

            Vector3 result = Vector3.zero;
            for (int i = ActiveMagnets.Count - 1; i >= 0; i--)
            {
                var m = ActiveMagnets[i];
                if (m == null || !m.isActiveAndEnabled)
                {
                    ActiveMagnets.RemoveAt(i);
                    continue;
                }
                if (m.strength <= 0f || m.mode != RadiationMagnetMode.Lorentz) continue;
                if (m.fieldSources == null || m.fieldSources.Length == 0)
                {
                    result += m.EvaluateSource(m.transform, m.polarity, position, velocity, chargeToMass);
                    continue;
                }

                foreach (FieldSource source in m.fieldSources)
                {
                    if (source == null || source.origin == null) continue;
                    result += m.EvaluateSource(source.origin, source.polarity, position, velocity, chargeToMass);
                }
            }
            return result;
        }

        public static Vector3 EvaluateLinearAcceleration(Vector3 position, Vector3 velocity, RadiationParticle particle)
        {
            if (particle == null) return Vector3.zero;
            float chargeToMass = particle.ChargeToMass;
            if (chargeToMass == 0f || ActiveMagnets.Count == 0) return Vector3.zero;

            float absChargeToMass = Mathf.Abs(chargeToMass);
            float referenceSpeed = particle.Source != null
                ? Mathf.Max(1f, particle.Source.ParticleSpeed)
                : Mathf.Max(1f, velocity.magnitude);

            Vector3 result = Vector3.zero;
            for (int i = ActiveMagnets.Count - 1; i >= 0; i--)
            {
                var m = ActiveMagnets[i];
                if (m == null || !m.isActiveAndEnabled)
                {
                    ActiveMagnets.RemoveAt(i);
                    continue;
                }
                if (m.strength <= 0f || m.mode != RadiationMagnetMode.Unipolar) continue;
                if (m.fieldSources == null || m.fieldSources.Length == 0)
                {
                    result += m.EvaluateUnipolarSource(m.transform, m.polarity, position, referenceSpeed, absChargeToMass);
                    continue;
                }

                foreach (FieldSource source in m.fieldSources)
                {
                    if (source == null || source.origin == null) continue;
                    result += m.EvaluateUnipolarSource(source.origin, m.polarity, position, referenceSpeed, absChargeToMass);
                }
            }
            return result;
        }

        private Vector3 EvaluateUnipolarSource(Transform origin, RadiationMagnetPolarity unipolarPolarity,
            Vector3 position, float referenceSpeed, float absChargeToMass)
        {
            Vector3 delta = position - origin.position;
            float distSq = delta.sqrMagnitude;
            if (distSq < 1e-12f) return Vector3.zero;

            float dist = Mathf.Sqrt(distSq);
            float field = strength;
            if (!affectParticlesOutsideRadius)
            {
                if (dist >= radius) return Vector3.zero;
                field *= Mathf.Pow(Mathf.Clamp01(1f - dist / radius), falloff);
            }

            float radialSign = unipolarPolarity == RadiationMagnetPolarity.Attract ? -1f : 1f;
            Vector3 acceleration = (delta / dist) * (radialSign * absChargeToMass * field * referenceSpeed);
            if (maxAcceleration > 0f)
                acceleration = Vector3.ClampMagnitude(acceleration, maxAcceleration);
            return acceleration;
        }

        private Vector3 EvaluateSource(Transform origin, RadiationMagnetPolarity sourcePolarity,
            Vector3 position, Vector3 velocity, float chargeToMass)
        {
            float field = strength;
            if (!affectParticlesOutsideRadius)
            {
                float distSq = (position - origin.position).sqrMagnitude;
                if (distSq >= radius * radius) return Vector3.zero;
                field *= Mathf.Pow(Mathf.Clamp01(1f - Mathf.Sqrt(distSq) / radius), falloff);
            }
            float sign = sourcePolarity == RadiationMagnetPolarity.Attract ? 1f : -1f;
            Vector3 omega = chargeToMass * sign * field * origin.up;
            if (maxAcceleration > 0f && velocity.sqrMagnitude > 1e-12f)
                omega = Vector3.ClampMagnitude(omega, maxAcceleration / velocity.magnitude);
            return omega;
        }

        public static Vector3 EvaluateAcceleration(Vector3 position, Vector3 velocity, RadiationParticle particle) =>
            Vector3.Cross(velocity, EvaluateAngularVelocity(position, velocity, particle)) +
            EvaluateLinearAcceleration(position, velocity, particle);
        public static float GetMaximumParticleSpeed()
        {
            float max = float.PositiveInfinity;
            for (int i = 0; i < ActiveMagnets.Count; i++) if (ActiveMagnets[i] != null && ActiveMagnets[i].isActiveAndEnabled) max = Mathf.Min(max, ActiveMagnets[i].maxParticleSpeed);
            return max;
        }

        public string InspectorTitle => "Магнит";
        public string InspectorSummary =>
            mode == RadiationMagnetMode.Unipolar
                ? $"Поле {strength:0.00} · радиус {radius:0.00} · {(polarity == RadiationMagnetPolarity.Attract ? "притяжение" : "отталкивание")}" + (enabled ? "" : " · выключен")
                : $"Поле {strength:0.00} · радиус {radius:0.00}" + (enabled ? "" : " · выключен");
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
            string polarityButtonLabel = mode == RadiationMagnetMode.Unipolar
                ? (polarity == RadiationMagnetPolarity.Attract
                    ? "Поменять полярность (притяжение)"
                    : "Поменять полярность (отталкивание)")
                : "Поменять полярность";
            fields.Add(InspectField.Button(8, polarityButtonLabel));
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
                case 8:
                    if (mode == RadiationMagnetMode.Unipolar)
                    {
                        polarity = polarity == RadiationMagnetPolarity.Attract
                            ? RadiationMagnetPolarity.Repel
                            : RadiationMagnetPolarity.Attract;
                    }
                    else
                    {
                        Vector3 localAngles = transform.localEulerAngles;
                        localAngles.x = Mathf.Repeat(localAngles.x + 180f, 360f);
                        transform.localEulerAngles = localAngles;
                    }
                    break;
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
            if (fieldSources == null || fieldSources.Length == 0)
            {
                DrawSourceGizmo(transform, polarity);
                return;
            }
            foreach (FieldSource source in fieldSources)
                if (source != null && source.origin != null)
                    DrawSourceGizmo(source.origin, mode == RadiationMagnetMode.Unipolar ? polarity : source.polarity);
        }

        private void DrawSourceGizmo(Transform origin, RadiationMagnetPolarity sourcePolarity)
        {
            Gizmos.color = sourcePolarity == RadiationMagnetPolarity.Attract
                ? new Color(.1f, .4f, 1f, .3f)
                : new Color(1f, .15f, .1f, .3f);
            Gizmos.DrawWireSphere(origin.position, radius);
            if (mode == RadiationMagnetMode.Lorentz)
                Gizmos.DrawLine(origin.position, origin.position + origin.up * .5f);
        }
    }
}
