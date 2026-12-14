using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

// Builds the page. Run from the command line (see build.command):
//   Unity -batchmode -quit -projectPath . -buildTarget WebGL -executeMethod Build.Web
public static class Build
{
    public static void Web()
    {
        PlayerSettings.productName = "Crowd Tower";
        PlayerSettings.companyName = "Crowd Tower";
        PlayerSettings.colorSpace = ColorSpace.Linear;   // light is added up in linear light, as in the browser version
        PlayerSettings.runInBackground = true;           // a wall screen keeps going when the window is not in front
        PlayerSettings.SplashScreen.show = false;
        PlayerSettings.WebGL.template = "PROJECT:Tower";
        // gzip with the unpacker built in, so the files load from any plain file server
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
        PlayerSettings.WebGL.decompressionFallback = true;

        // the camera code reads the mouse, keys and touches through Unity's built-in input
        var player = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset")[0]);
        player.FindProperty("activeInputHandler").intValue = 0;
        player.ApplyModifiedPropertiesWithoutUndo();

        // pictures come in at their own size (the people's sheets are 1024 x 1024, the sign sheet 1536 x 3456), with smaller copies for far away.
        // The people's sheets are stored compressed (DXT5, a sixth of the memory): there are dozens of them, and alpha has to survive, it marks
        // the clothes.
        foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { "Assets/Resources" }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var t = (TextureImporter)AssetImporter.GetAtPath(path);
            bool person = path.StartsWith("Assets/Resources/People/");
            TextureImporterPlatformSettings web = t.GetPlatformTextureSettings("WebGL");
            if (t.npotScale == TextureImporterNPOTScale.None && t.maxTextureSize == 4096 && t.anisoLevel == 8 && (!person || (web.overridden && web.format == TextureImporterFormat.DXT5))) continue;
            t.npotScale = TextureImporterNPOTScale.None; t.maxTextureSize = 4096; t.anisoLevel = 8;
            t.mipmapEnabled = true; t.wrapMode = TextureWrapMode.Clamp; t.alphaIsTransparency = false;
            if (person) t.SetPlatformTextureSettings(new TextureImporterPlatformSettings { name = "WebGL", overridden = true, format = TextureImporterFormat.DXT5, maxTextureSize = 4096 });
            t.SaveAndReimport();
        }

        // smooth edges at every quality level; the page's drawing surface takes this when it is made
        int level = QualitySettings.GetQualityLevel();
        for (int q = 0; q < QualitySettings.names.Length; q++)
        {
            QualitySettings.SetQualityLevel(q, false);
            QualitySettings.antiAliasing = 4;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Enable;
        }
        QualitySettings.SetQualityLevel(level, false);

        // The crowd's materials are made while the page runs, so a build sees nobody using instanced drawing and would strip it out.
        // Two things keep it: these saved materials with instancing on, and the project told to keep every instancing variant.
        var graphics = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset")[0]);
        graphics.FindProperty("m_InstancingStripping").intValue = 2;   // Keep All
        graphics.ApplyModifiedPropertiesWithoutUndo();
        Directory.CreateDirectory("Assets/Resources/Materials");
        foreach (string name in new[] { "People", "Blob" })
        {
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Resources/Shaders/" + name + ".shader");
            if (shader == null) Fail("no shader for " + name);
            AssetDatabase.CreateAsset(new Material(shader) { enableInstancing = true }, "Assets/Resources/Materials/" + name + ".mat");
        }

        // everything is made in code when the page starts (Tower.Begin), so the one scene is empty
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorSceneManager.SaveScene(scene, "Assets/Main.unity");
        AssetDatabase.SaveAssets();

        // Always pack the content again. When only scripts changed Unity reuses the packed content ("Not rebuilding Data files"), and then
        // leaves an engine class the scripts need out of the page: it starts with "Could not produce class with ID 115" a hundred times over.
        if (Directory.Exists("Library/PlayerDataCache")) Directory.Delete("Library/PlayerDataCache", true);

        BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Main.unity" }, locationPathName = "Build/web", target = BuildTarget.WebGL, options = BuildOptions.None,
        });
        if (report.summary.result != BuildResult.Succeeded) Fail("the build " + report.summary.result.ToString().ToLower());
        Debug.Log("Crowd Tower: built Build/web, " + (report.summary.totalSize / 1e6).ToString("F1") + " MB");
    }

    static void Fail(string why)
    {
        Debug.LogError("Crowd Tower: " + why);
        EditorApplication.Exit(1);
    }
}
