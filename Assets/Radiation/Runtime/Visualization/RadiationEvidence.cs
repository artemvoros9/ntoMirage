#if DEVELOPMENT_BUILD || UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;

namespace RadiationSimulation
{
    /// <summary>Opt-in smoke test, screenshots and a 5000-particle Development Player capture.</summary>
    internal sealed class RadiationEvidence : MonoBehaviour
    {
        // Имена соответствуют реально существующим сценам в Assets/Scenes.
        private static readonly string[] Scenes = { "Scenario_ConcreteAttenuation", "Scenario_MirrorMagnet", "demio" };
        private string folder;
        private bool smokePassed = true;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Launch()
        {
            string[] args = Environment.GetCommandLineArgs();
            int arg = Array.IndexOf(args, "-radiation-evidence");
            if (arg < 0 || arg + 1 >= args.Length) return;
            var go = new GameObject("Radiation QA runner");
            DontDestroyOnLoad(go);
            var runner = go.AddComponent<RadiationEvidence>();
            runner.folder = Path.GetFullPath(args[arg + 1]);
            runner.StartCoroutine(runner.Run());
        }

        private IEnumerator Run()
        {
            Directory.CreateDirectory(folder);
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            UnityEngine.Random.InitState(41);
            var path = Path.Combine(folder, "verification.txt");
            using var report = new StreamWriter(path, false);
            report.WriteLine($"{Application.unityVersion} | {SystemInfo.processorType} | {SystemInfo.graphicsDeviceName} | {Screen.width}x{Screen.height}");
            float reference = RadiationMath.InverseSquare(4f, 4f, 2f);
            Check(report, Mathf.Approximately(reference, 1f) && Mathf.Approximately(RadiationMath.Transmission(2f, 3f, .5f), Mathf.Exp(-3f)), "Inverse square & exponential transmission");

            foreach (string scene in Scenes)
            {
                yield return SceneManager.LoadSceneAsync(scene);
                yield return new WaitForSeconds(4f);
                report.WriteLine(scene);
                if (scene == Scenes[0])
                {
                    float thin = Dose("Thin panel detector");
                    float thick = Dose("Thick panel detector");
                    float open = Dose("Unshielded reference");
                    Check(report, thin > thick && thick > 0 && open > thin,
                        FormattableString.Invariant($"Thin {thin:F4}, thick {thick:F4}, open {open:F4}"));
                }
                else if (scene == Scenes[1])
                {
                    var magnets = FindObjectsByType<RadiationMagnet>();
                    int active = 0;
                    foreach (var magnet in magnets) if (magnet.isActiveAndEnabled && magnet.Strength > 0f) active++;
                    float dose = Dose("Box receiver");
                    Check(report, magnets.Length == 3 && active == 1 && dose > 0f,
                        FormattableString.Invariant($"Magnets {magnets.Length}, active {active}, receiver dose {dose:F4}"));
                    if (active == 1 && dose > 0)
                    {
                        yield return Capture(scene + ".png");
                        foreach (var magnet in magnets) magnet.enabled = false;
                        GameObject.Find("Box receiver").GetComponent<RadiationDosimeter>().ResetDose();
                        yield return new WaitForSeconds(1.1f);
                        float residual = Dose("Box receiver");
                        yield return new WaitForSeconds(1.1f);
                        float added = Dose("Box receiver") - residual;
                        Check(report, Mathf.Abs(added) < .001f, FormattableString.Invariant($"Receiver without magnetic field: delta {added:F4}"));
                        report.Flush();
                        continue;
                    }
                }
                else
                {
                    var target = FindAnyObjectByType<CriticalRadiationObject>();
                    float side = Dose("Secondary emission detector");
                    Check(report, target != null && target.IsActivated && target.ActivatedSource.FlowShape == RadiationFlowShape.Omnidirectional && side > 0f,
                        FormattableString.Invariant($"Activated: {target != null && target.IsActivated}, side detector {side:F4}"));
                    var chamber = FindAnyObjectByType<RadiationSpeedReducer>().GetComponent<Collider>().bounds;
                    bool slows = false, exits = false;
                    foreach (var particle in RadiationParticleSimulation.ActiveParticles)
                    {
                        if (particle.Source == target.ActivatedSource) continue;
                        if (chamber.Contains(particle.Position) && particle.Velocity.magnitude < 3f) slows = true;
                        if (particle.Position.x > chamber.max.x + .2f && Mathf.Abs(particle.Velocity.magnitude - 8f) < .01f) exits = true;
                    }
                    Check(report, slows && exits, "Gas retards particles inside and restores speed outside");
                }
                report.Flush();
                yield return Capture(scene + ".png");
            }

            // Run a live physics step without the UI module.
            var ui = FindAnyObjectByType<RadiationSandboxController>();
            var primaryObject = GameObject.Find("Primary emitter") ?? GameObject.Find("Radiation Source - Cone");
            var primary = primaryObject != null ? primaryObject.GetComponent<RadiationSource>() : FindAnyObjectByType<RadiationSource>();
            if (primary == null) { Check(report, false, "Primary emitter exists"); yield break; }
            if (ui != null) ui.enabled = false;
            primary.ClearParticles();
            primary.EmitBurst(5);
            yield return new WaitForFixedUpdate();
            Check(report, primary.ActiveParticleCount >= 5 && RadiationParticleSimulation.ActiveParticles[0].TraveledDistance > 0f,
                "Simulation advances with UI disabled");
            if (ui != null) ui.enabled = true;

            yield return SceneManager.LoadSceneAsync(Scenes[0]);
            yield return null;
            primaryObject = GameObject.Find("Primary emitter") ?? GameObject.Find("Radiation Source - Cone");
            primary = primaryObject != null ? primaryObject.GetComponent<RadiationSource>() : FindAnyObjectByType<RadiationSource>();
            if (primary == null) { Check(report, false, "Concrete primary emitter exists"); yield break; }
            primary.ConfigureRuntime(0f, 8f, 4f, .27f, 12f, 18f, RadiationFlowShape.Cone);
            primary.Prewarm(5000);
            float start = Time.realtimeSinceStartup;
            do
            {
                primary.EmitBurst(5000 - primary.ActiveParticleCount);
                yield return null;
            } while (Time.realtimeSinceStartup - start < 4f);
            yield return CaptureWhileFull(primary);

            Profiler.logFile = Path.Combine(folder, "concrete-5000.raw");
            Profiler.enableBinaryLog = true;
            Profiler.enabled = true;
            RadiationParticleSimulation.MeasureAllocations = true;
            long before = RadiationParticleSimulation.StepAllocatedBytes;
            start = Time.realtimeSinceStartup;
            int frames = 0, minParticles = 5000;
            float slowestFrame = 0f;
            do
            {
                primary.EmitBurst(5000 - primary.ActiveParticleCount);
                minParticles = Mathf.Min(minParticles, primary.ActiveParticleCount);
                frames++;
                yield return null;
                slowestFrame = Mathf.Max(slowestFrame, Time.unscaledDeltaTime);
            } while (Time.realtimeSinceStartup - start < 3f);
            RadiationParticleSimulation.MeasureAllocations = false;
            Profiler.enabled = false;
            Profiler.enableBinaryLog = false;
            float fps = frames / (Time.realtimeSinceStartup - start);
            long bytes = RadiationParticleSimulation.StepAllocatedBytes - before;
            report.WriteLine(FormattableString.Invariant($"Concrete load: {minParticles} active at render, {fps:F1} average FPS, max frame {slowestFrame * 1000f:F1} ms, Radiation.FixedStep allocated {bytes} B total (3 s, Profiler recording enabled)."));
            report.WriteLine(fps >= 60f && minParticles == 5000 && bytes == 0 ? "PASS performance target" : "NOT MET performance target on this run");
            report.WriteLine(smokePassed ? "PASS scenario smoke tests" : "FAIL scenario smoke tests");
            report.Flush();
            Application.Quit(smokePassed ? 0 : 1);
        }

        private IEnumerator CaptureWhileFull(RadiationSource source)
        {
            string path = Path.Combine(folder, "Concrete-5000.png");
            source.EmitBurst(5000 - source.ActiveParticleCount);
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(path);
            for (int i = 0; i < 20 && !File.Exists(path); i++)
            {
                source.EmitBurst(5000 - source.ActiveParticleCount);
                yield return null;
            }
        }

        private IEnumerator Capture(string name)
        {
            yield return new WaitForEndOfFrame();
            ScreenCapture.CaptureScreenshot(Path.Combine(folder, name));
            yield return null;
        }

        private static float Dose(string name) => GameObject.Find(name)?.GetComponent<RadiationDosimeter>().Dose ?? 0f;

        private void Check(TextWriter report, bool condition, string message)
        {
            report.WriteLine((condition ? "PASS " : "FAIL ") + message);
            smokePassed &= condition;
        }
    }
}
#endif
