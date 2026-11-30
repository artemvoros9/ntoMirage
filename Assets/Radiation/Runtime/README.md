# Radiation Sandbox

- **Core** — `RadiationSource` emits into a prewarmed pool. `OpaqueRadiationBarrier` is the reusable full-blocking collider component; use `AttenuatingRadiationBarrier` for configurable attenuation.
 `RadiationParticleSimulation` runs one fixed-step loop; each particle has its own position, velocity, lifetime and traveled distance.
- **Visualization** — `RadiationParticleView` reads the active snapshot and submits URP instance batches. The particle prefab's legacy Renderer is disabled. Particle size and opacity use the current-to-initial intensity ratio.
- **UI** — `RadiationSandboxController` reads `IInspectable`, `IRadiationEmitterControl` and `IRadiationTelemetry`, and notifies `ISelectionAware` when selecting. Scenes own their field and equipment; the controller is optional.

Use `IRadiationInteraction` for surface effects (blocking, attenuation, reflection) and `IRadiationVolume` for effects along a segment. Use one convex collider per volume. The volume callback sees intensity sampled at the midpoint of the clipped chord and speed used for that segment. Moving a collider is synchronized at the beginning of the next physics step. If interactions are added or removed at runtime, call `RadiationColliderCache.Invalidate` for the affected collider.

The project deliberately uses simulation units, not calibrated dose units: `I = I₀ × transmission × InverseSquare(traveledDistance)`. The attenuation factor is multiplicative. Dose is integrated using `I(midpoint) × length / speed`. The moderator applies its speed multiplier for the next substep while the particle stays inside; the boundary is not integrated as a separate substep.

See `Documentation/DELIVERY.md` for launch and verification commands.
