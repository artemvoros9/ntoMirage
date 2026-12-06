using System;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace RadiationSimulation
{
    
    [DisallowMultipleComponent]
    public sealed class RadiationUiModuleToggle : MonoBehaviour
    {
        private RadiationSandboxController controller;
        public bool UiEnabled => controller != null && controller.isActiveAndEnabled;

        public void Initialize(RadiationSandboxController target) => controller = target;

        private void Start()
        {
            if (controller == null) controller = GetComponent<RadiationSandboxController>();
            bool startWithoutUi = false;
#if RADIATION_DEMO_NO_UI && !UNITY_EDITOR
            startWithoutUi = true;
#endif
            foreach (string argument in Environment.GetCommandLineArgs())
            {
                if (string.Equals(argument, "--no-ui", StringComparison.OrdinalIgnoreCase)) startWithoutUi = true;
                if (string.Equals(argument, "--with-ui", StringComparison.OrdinalIgnoreCase)) startWithoutUi = false;
            }
            if (startWithoutUi) SetUiEnabled(false);
        }

        private void Update()
        {
#if ENABLE_INPUT_SYSTEM
            bool pressed = Keyboard.current != null && Keyboard.current.f2Key.wasPressedThisFrame;
#else
            bool pressed = Input.GetKeyDown(KeyCode.F2);
#endif
            if (pressed) ToggleUi();
        }

        public void ToggleUi() => SetUiEnabled(!UiEnabled);

        public void SetUiEnabled(bool enabled)
        {
            if (controller == null) return;
            controller.enabled = enabled;
            Debug.Log($"[UI Module] {(enabled ? "enabled" : "disabled")}; simulation continues. F2 toggles UI.", this);
        }
    }
}
