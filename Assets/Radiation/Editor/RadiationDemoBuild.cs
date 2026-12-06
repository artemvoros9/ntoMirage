using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace RadiationSimulation.Editor
{
    public static class RadiationDemoBuild
    {
        [MenuItem("Tools/Radiation/Build Windows Demo (UI Off, F2 to Toggle)")]
        public static void BuildWindowsDemo()
        {
            string[] scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0) throw new InvalidOperationException("No enabled build scenes.");
            string output = Path.GetFullPath("Builds/UiModuleDemo/RadiationDemo.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
                
                extraScriptingDefines = new[] { "RADIATION_DEMO_NO_UI" }
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"Demo build failed: {report.summary.result}");
            Debug.Log($"[UI Demo] Build ready: {output}. F2 enables/disables the UI module.");
        }
    }
}
