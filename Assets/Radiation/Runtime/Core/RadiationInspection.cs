using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    /// <summary>Тип элемента в описании свойств объекта.</summary>
    public enum InspectFieldKind { Header, Info, Slider, IntSlider, Toggle, Choice, Button }

    /// <summary>
    /// Описание одного свойства объекта симуляции. Объект сам перечисляет свои
    /// свойства, любой UI (IMGUI, uGUI, консоль) только рисует их и возвращает
    /// изменения через <see cref="IInspectable.ApplyProperties"/>.
    /// </summary>
    public struct InspectField
    {
        public int Id;
        public InspectFieldKind Kind;
        public string Label;
        public string Hint;
        public float Value;
        public float Min;
        public float Max;
        public string Format;
        public string[] Options;

        public bool BoolValue => Value > 0.5f;
        public int IntValue => Mathf.RoundToInt(Value);

        public static InspectField Header(string text) => new InspectField { Id = -1, Kind = InspectFieldKind.Header, Label = text };
        public static InspectField Info(string text) => new InspectField { Id = -1, Kind = InspectFieldKind.Info, Label = text };

        public static InspectField Slider(int id, string label, float value, float min, float max, string format, string hint) =>
            new InspectField { Id = id, Kind = InspectFieldKind.Slider, Label = label, Value = value, Min = min, Max = max, Format = format, Hint = hint };

        public static InspectField IntSlider(int id, string label, int value, int min, int max, string hint) =>
            new InspectField { Id = id, Kind = InspectFieldKind.IntSlider, Label = label, Value = value, Min = min, Max = max, Format = "0", Hint = hint };

        public static InspectField Toggle(int id, string label, bool value, string hint) =>
            new InspectField { Id = id, Kind = InspectFieldKind.Toggle, Label = label, Value = value ? 1f : 0f, Hint = hint };

        public static InspectField Choice(int id, string label, int index, string[] options) =>
            new InspectField { Id = id, Kind = InspectFieldKind.Choice, Label = label, Value = index, Options = options };

        public static InspectField Button(int id, string label, string hint = null) =>
            new InspectField { Id = id, Kind = InspectFieldKind.Button, Label = label, Hint = hint };
    }

    /// <summary>Команда от UI: новое значение свойства (для кнопок значение = 1).</summary>
    public readonly struct InspectData
    {
        public readonly int PropertyId;
        public readonly float Value;

        public InspectData(int propertyId, float value)
        {
            PropertyId = propertyId;
            Value = value;
        }

        public bool AsBool => Value > 0.5f;
        public int AsInt => Mathf.RoundToInt(Value);
    }

    /// <summary>Как объект участвует в выборе мышью и группировке модели.</summary>
    public enum InspectableRole
    {
        /// <summary>Самостоятельный объект (магнит, дозиметр, критический объект…).</summary>
        Standalone,
        /// <summary>Излучатель: модель с одним излучателем перемещается целиком.</summary>
        Emitter,
        /// <summary>Часть модели излучателя (экран, зеркало), не мешает выбирать модель целиком.</summary>
        ModelPart
    }

    /// <summary>
    /// Единственный канал между UI и объектами симуляции: UI читает описание
    /// свойств и отправляет изменения, не зная конкретных классов ядра.
    /// </summary>
    public interface IInspectable
    {
        string InspectorTitle { get; }
        string InspectorSummary { get; }
        int InspectorOrder { get; }
        InspectableRole SelectionRole { get; }
        bool CanBeSelected { get; }
        void DescribeProperties(List<InspectField> fields);
        void ApplyProperties(in InspectData data);
    }

    /// <summary>Объект, который UI показывает в общей панели без выбора (поле дозиметров, сценарий).</summary>
    public interface IGlobalInspectable : IInspectable
    {
        string GlobalPanelTitle { get; }
    }

    /// <summary>Получает уведомление о выборе мышью (например, чтобы включить свой Renderer для обводки).</summary>
    public interface ISelectionAware
    {
        void OnSelectionChanged(bool selected);
    }

    /// <summary>A selectable model that owns a child emitter.</summary>
    public interface IEmitterHost { }

    /// <summary>Позволяет дочернему компоненту указать объект, который должен перемещаться при выборе.</summary>
    public interface IMovementTargetProvider
    {
        Transform MovementTarget { get; }
    }

    /// <summary>Снимок состояния частицы для отображения в UI.</summary>
    public readonly struct RadiationParticleInfo
    {
        public readonly RadiationParticleType Type;
        public readonly float Intensity;
        public readonly float RemainingLifetime;
        public readonly float TraveledDistance;
        public readonly float Speed;

        public RadiationParticleInfo(RadiationParticleType type, float intensity, float remainingLifetime, float traveledDistance, float speed)
        {
            Type = type;
            Intensity = intensity;
            RemainingLifetime = remainingLifetime;
            TraveledDistance = traveledDistance;
            Speed = speed;
        }
    }

    /// <summary>Управление излучателем из UI (залп, очистка, пуск/стоп, список частиц).</summary>
    public interface IRadiationEmitterControl
    {
        string EmitterName { get; }
        int ActiveParticleCount { get; }
        int MaxParticles { get; }
        bool EmissionEnabled { get; set; }
        int EmitBurst(int count);
        void ClearParticles();
        void CopyParticleInfo(List<RadiationParticleInfo> destination, int maxCount);
    }

    /// <summary>Телеметрия ядра для информационной панели.</summary>
    public interface IRadiationTelemetry
    {
        int ActiveParticleCount { get; }
        int ActiveEmitterCount { get; }
        float LastStepMilliseconds { get; }
        int LastStepSubsteps { get; }
    }
}
