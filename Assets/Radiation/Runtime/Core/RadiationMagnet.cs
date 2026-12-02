using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    // Kept numeric values for compatibility with existing serialized scenes.
    public enum RadiationMagnetPolarity { Attract, Repel }

    /// <summary>Uniform-ish magnetic field whose force is the Lorentz q/m(v x B).</summary>
    public sealed class RadiationMagnet : MonoBehaviour, IInspectable, IMovementTargetProvider
    {
        private static readonly List<RadiationMagnet> ActiveMagnets = new();
        [Tooltip("Необязательно: объект, который должен перемещаться при выборе магнита. Если не задан, используется корень модели.")]
        [SerializeField] private Transform movementTarget;
        [SerializeField, Min(0.01f)] private float radius = 3f;
        [SerializeField, Min(0f)] private float strength = 8f;
        [SerializeField] private RadiationMagnetPolarity polarity = RadiationMagnetPolarity.Attract;
        [SerializeField, Range(0.1f, 4f)] private float falloff = 2f;
        [SerializeField, Min(0f)] private float maxAcceleration = 100f;
        [SerializeField, Min(0f)] private float maxParticleSpeed = 50f;
        [SerializeField] private bool affectParticlesOutsideRadius;
        public float Radius => radius;
        public float Strength => strength;
        public RadiationMagnetPolarity Polarity => polarity;
        public float Falloff => falloff;
        public float MaxAcceleration => maxAcceleration;
        public float MaxParticleSpeed => maxParticleSpeed;
        public bool AffectParticlesOutsideRadius => affectParticlesOutsideRadius;
        public Transform MovementTarget => movementTarget != null ? movementTarget : transform.root;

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

        /// <summary>Angular velocity qB/m; B follows the magnet's local up axis.</summary>
        public static Vector3 EvaluateAngularVelocity(Vector3 position, Vector3 velocity, RadiationParticle particle)
        {
            if (particle == null) return Vector3.zero;
            // Гамма-кванты нейтральны (q/m = 0), а без активных магнитов поле
            // равно нулю: выходим сразу, не обходя магниты впустую.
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
                if (m.strength <= 0f) continue;
                Transform magnetTransform = m.transform;
                Vector3 delta = position - magnetTransform.position;
                float radius = m.radius;
                float field = m.strength;
                if (!m.affectParticlesOutsideRadius)
                {
                    // Сравнение квадратов расстояний без извлечения корня: частицы
                    // вне радиуса (самый частый случай) отбрасываются дешёвой
                    // операцией, Mathf.Sqrt вызывается только внутри радиуса.
                    float distSq = delta.sqrMagnitude;
                    float radiusSq = radius * radius;
                    if (distSq >= radiusSq) continue;
                    field *= Mathf.Pow(Mathf.Clamp01(1f - Mathf.Sqrt(distSq) / radius), m.falloff);
                }
                float sign = m.polarity == RadiationMagnetPolarity.Attract ? 1f : -1f;
                Vector3 omega = chargeToMass * sign * field * magnetTransform.up;
                // Limit excessive curvature without ever adding velocity along the field.
                if (m.maxAcceleration > 0f && velocity.sqrMagnitude > 1e-12f)
                    omega = Vector3.ClampMagnitude(omega, m.maxAcceleration / velocity.magnitude);
                result += omega;
            }
            return result;
        }

        public static Vector3 EvaluateAcceleration(Vector3 position, Vector3 velocity, RadiationParticle particle) =>
            Vector3.Cross(velocity, EvaluateAngularVelocity(position, velocity, particle));
        public static float GetMaximumParticleSpeed()
        {
            float max = float.PositiveInfinity;
            for (int i = 0; i < ActiveMagnets.Count; i++) if (ActiveMagnets[i] != null && ActiveMagnets[i].isActiveAndEnabled) max = Mathf.Min(max, ActiveMagnets[i].maxParticleSpeed);
            return max;
        }

        private static readonly string[] PolarityOptions = { "B +локальная Y", "B −локальная Y" };
        public string InspectorTitle => "Магнит";
        public string InspectorSummary => $"Поле {strength:0.00} · радиус {radius:0.00}" + (enabled ? "" : " · выключен");
        public int InspectorOrder => 3;
        // Магнит часто является дочерней частью составной модели. Помечаем его
        // частью модели, чтобы RadiationSandboxController поднимал перемещение
        // к корню объекта, а не оставлял на дочернем Transform.
        public InspectableRole SelectionRole => InspectableRole.ModelPart;
        public bool CanBeSelected => true;
        public void DescribeProperties(List<InspectField> fields)
        {
            fields.Add(InspectField.Toggle(1, "Влияние на частицы", enabled, ""));
            fields.Add(InspectField.Slider(2, "Радиус", radius, .01f, 20f, "0.00", ""));
            fields.Add(InspectField.Slider(3, "Сила поля", strength, 0f, 80f, "0.00", ""));
            fields.Add(InspectField.Choice(4, "Полярность", (int)polarity, PolarityOptions));
            fields.Add(InspectField.Slider(5, "Спад поля", falloff, .1f, 4f, "0.00", ""));
            fields.Add(InspectField.Slider(6, "Предел ускорения", maxAcceleration, 0f, 200f, "0.0", "0: без ограничения."));
            fields.Add(InspectField.Toggle(7, "Поле вне радиуса", affectParticlesOutsideRadius, ""));
        }
        public void ApplyProperties(in InspectData data)
        {
            switch (data.PropertyId)
            {
                case 1: enabled = data.AsBool; break;
                case 2: radius = Mathf.Max(.01f, data.Value); break;
                case 3: strength = Mathf.Max(0f, data.Value); break;
                case 4: polarity = (RadiationMagnetPolarity)Mathf.Clamp(data.AsInt, 0, 1); break;
                case 5: falloff = Mathf.Clamp(data.Value, .1f, 4f); break;
                case 6: maxAcceleration = Mathf.Max(0f, data.Value); break;
                case 7: affectParticlesOutsideRadius = data.AsBool; break;
            }
        }
        private void OnValidate()
        {
            radius = Mathf.Max(.01f, radius);
            strength = Mathf.Max(0f, strength);
            maxAcceleration = Mathf.Max(0f, maxAcceleration);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.color = polarity == RadiationMagnetPolarity.Attract
                ? new Color(.1f, .4f, 1f, .3f)
                : new Color(1f, .15f, .1f, .3f);
            Gizmos.DrawWireSphere(transform.position, radius);
            Gizmos.DrawLine(transform.position, transform.position + transform.up * .5f);
        }
    }
}
