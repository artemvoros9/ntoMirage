# ТВР — матрица соответствия

| Требование | Реализация | Проверка / статус |
|---|---|---|
| Omni / cone / ray | `RadiationSource` (`RadiationFlowShape`) | Реализовано; enum и runtime-конфигурация |
| Lifetime variation | `RadiationSource.SampleLifetime` | Реализовано; параметризованный диапазон |
| Inverse-square falloff | `RadiationMath.InverseSquare` | Реализовано; автотестов нет, проверка в Unity |
| Individual physics objects | `RadiationParticle` + kinematic Rigidbody | Реализовано; prefab/сцена требуют Unity-проверки |
| Lorentz force | `RadiationMagnet` + `RadiationMath.RotateByAngularVelocity` | Реализовано; проверка в Play Mode |
| Opaque barrier | `AttenuatingRadiationBarrier.opaque` | Реализовано; проверка в Unity |
| Exponential barrier | `AttenuatingRadiationBarrier.GetTransmission` → `exp(-μ·ρ·L)` | Реализовано; проверка в Unity |
| Reflection | `RadiationMirror` → `Reflected` | Реализовано; проверка в Unity |
| Gas moderator | `RadiationSpeedReducer` (`IRadiationVolume`) | Реализовано; trigger volume требует Unity-проверки |
| Dosimeters | `RadiationDosimeterField` + `RadiationDosimeter` | Реализовано; сцено-зависимая проверка требует Unity |
| Critical secondary source | `CriticalRadiationObject` | Реализовано; сценарная проверка требует Unity |
| Selection / outline / drag | `RadiationSandboxController` + `SelectionHighlight` | Реализовано; UI input требует Unity |
| Debug telemetry | `RadiationSandboxController` | Реализовано; runtime FPS/CPU/GPU зависит от Unity-профайлера |
| Three test presets | Сценарии/фабрики в проекте | Наличие сцен и Build Settings требует проверки в Unity |
| Particles module | `com.unity.modules.particlesystem` в `Packages/manifest.json` | Оставлен: код использует `ParticleSystemRenderer` в `SelectionHighlight`; удаление небезопасно |
| Presentation | `Radiation_Sandbox_Presentation.pptx` | 9 editable slides (артефакт проекта) |
| Artbook | `Radiation_Simulator_Artbook.md` | Technical/art direction документ |
