# Radiation Sandbox

- **Core** — `RadiationSource` emits into a prewarmed pool. `AttenuatingRadiationBarrier` is the collider-backed barrier component: enable its `opaque` toggle for full blocking, or leave it off and configure density/attenuation coefficient.
 `RadiationParticleSimulation` runs one fixed-step loop; each particle has its own position, velocity, lifetime and traveled distance.
- **Visualization** — `RadiationParticleView` reads the active snapshot and submits URP instance batches. The particle prefab's legacy Renderer is disabled. Particle size and opacity use the current-to-initial intensity ratio.
- **UI** — `RadiationSandboxController` reads `IInspectable`, `IRadiationEmitterControl` and `IRadiationTelemetry`, and notifies `ISelectionAware` when selecting. Scenes own their field and equipment; the controller is optional.

Use `IRadiationInteraction` for surface effects (blocking, attenuation, reflection) and `IRadiationVolume` for effects along a segment. Use one convex collider per volume. The volume callback sees intensity sampled at the midpoint of the clipped chord and speed used for that segment. Moving a collider is synchronized at the beginning of the next physics step. If interactions are added or removed at runtime, call `RadiationColliderCache.Invalidate` for the affected collider.

Volume components (`RadiationDosimeter`, `RadiationSpeedReducer`, `CriticalRadiationObject`) self-register in a scene-wide `RadiationVolumeRegistry` on `OnEnable`. The particle core skips the per-substep `OverlapCapsule` query entirely while the registry is empty, so a custom `IRadiationVolume` MonoBehaviour must call `RadiationVolumeRegistry.Register(this)` in `OnEnable` and `Unregister(this)` in `OnDisable` to keep that fast path correct.

The project deliberately uses simulation units, not calibrated dose units: `I = I₀ × transmission × InverseSquare(traveledDistance)`. The attenuation factor is multiplicative. Dose is integrated using `I(midpoint) × length / speed`. The moderator applies its speed multiplier for the next substep while the particle stays inside; the boundary is not integrated as a separate substep.

Launch any scene from `Assets/Scenes` (`1`, `2`, `3`) in Play Mode to run the sandbox. The project ships without an automated test suite; see `Documentation/REQUIREMENTS_MATRIX.md` for what still needs an in-editor check.
