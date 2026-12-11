using CardboardXR.Demos;
using CardboardXR.Demos.Browser;
using UnityEngine;

namespace ProjectBootstrap
{
    // A browser library tile and its empty starter scene, which DemoScenes saves on the next project build.
    class BrowserSetup : DemoSetup
    {
        public override string Name => "Browser";
        public override int Order => 60;

        public override DemoCatalog.Entry Entry => new()
        {
            Id = "browser",
            Title = "Spatial Browser",
            Description = "Open web pages and YouTube in movable, resizable windows. Type a web address with the phone keyboard.",
            Tagline = "Move and resize browser windows",
            Icon = "language",
            Tint = new Color(0.12f, 0.38f, 0.48f),
            Requirements = new DemoRequirements { SixDof = Need.On, Passthrough = Need.Off, Hands = Need.On },
        };

        public override void BuildScene(string folder)
        {
            new GameObject("Browser Demo").AddComponent<BrowserDemo>();
            var environment = DemoAssets.Environment();
            var grid = StereoBuilder.SaveAsset(DemoAssets.CreateGridTexture(), $"{folder}/Grid.asset");
            const float floorSize = 30f;
            DemoAssets.Floor(environment.transform,
                StereoBuilder.CreateMaterial("Browser Floor", DemoAssets.Unlit, Color.white, grid, floorSize / 0.5f, folder), floorSize);
        }
    }
}
