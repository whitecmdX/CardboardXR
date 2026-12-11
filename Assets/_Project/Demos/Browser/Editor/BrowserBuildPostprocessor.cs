using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;

namespace ProjectBootstrap
{
    // Link the system WebKit framework for the Browser demo's native WKWebView bridge.
    static class BrowserBuildPostprocessor
    {
        [PostProcessBuild(1000)]
        static void LinkWebKit(BuildTarget target, string path)
        {
            if (target != BuildTarget.iOS)
                return;

            var projectPath = PBXProject.GetPBXProjectPath(path);
            var project = new PBXProject();
            project.ReadFromFile(projectPath);
            project.AddFrameworkToProject(project.GetUnityFrameworkTargetGuid(), "WebKit.framework", false);
            project.WriteToFile(projectPath);
        }
    }
}
