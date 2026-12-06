using System.Collections.Generic;
using UnityEngine;

namespace RadiationSimulation
{
    
    public enum InspectFieldKind { Header, Info, Slider, IntSlider, Toggle, Choice, Button }

    
    
    
    
    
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

    
    public enum InspectableRole
    {
        
        Standalone,
        
        Emitter,
        
        ModelPart
    }

    
    
    
    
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

    
    public interface IGlobalInspectable : IInspectable
    {
        string GlobalPanelTitle { get; }
    }

    
    public interface ISelectionAware
    {
        void OnSelectionChanged(bool selected);
    }

    
    public interface IEmitterHost { }

    
    public interface IMovementTargetProvider
    {
        Transform MovementTarget { get; }
    }

    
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

    
    public interface IRadiationTelemetry
    {
        int ActiveParticleCount { get; }
        int ActiveEmitterCount { get; }
        float LastStepMilliseconds { get; }
        int LastStepSubsteps { get; }
    }
}
