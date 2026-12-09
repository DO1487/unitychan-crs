using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEditor.Rendering.Universal;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// One-shot project setup for the Unity 6 + URP upgrade, meant to be run headless:
//   Unity -batchmode -quit -projectPath <project> -executeMethod URPProjectSetup.SetupPipeline
//   Unity -batchmode -quit -projectPath <project> -executeMethod URPProjectSetup.ConvertMaterials
//   Unity -batchmode -quit -projectPath <project> -executeMethod URPProjectSetup.ReserializeAssets
//   Unity -batchmode -quit -projectPath <project> -executeMethod URPProjectSetup.ReportMaterials
public static class URPProjectSetup
{
    const string k_SettingsFolder = "Assets/Settings";
    const string k_PipelineAssetPath = k_SettingsFolder + "/UniversalRP.asset";
    const string k_RendererAssetPath = k_SettingsFolder + "/UniversalRP_Renderer.asset";
    const string k_LogPrefix = "[URPSetup] ";

    // Creates the URP asset + Universal Renderer, assigns it to Graphics settings and
    // every Quality level, and switches the project to Linear color space.
    public static void SetupPipeline()
    {
        if (!AssetDatabase.IsValidFolder(k_SettingsFolder))
            AssetDatabase.CreateFolder("Assets", "Settings");

        var pipelineAsset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(k_PipelineAssetPath);
        if (pipelineAsset == null)
        {
            var rendererData = CreateRendererData();
            pipelineAsset = UniversalRenderPipelineAsset.Create(rendererData);
            AssetDatabase.CreateAsset(pipelineAsset, k_PipelineAssetPath);
            Debug.Log(k_LogPrefix + "Created " + k_PipelineAssetPath + " with renderer " + AssetDatabase.GetAssetPath(rendererData));
        }
        else
        {
            Debug.Log(k_LogPrefix + "Reusing existing " + k_PipelineAssetPath);
        }

        GraphicsSettings.defaultRenderPipeline = pipelineAsset;

        int previousLevel = QualitySettings.GetQualityLevel();
        string[] names = QualitySettings.names;
        for (int i = 0; i < names.Length; i++)
        {
            QualitySettings.SetQualityLevel(i, false);
            QualitySettings.renderPipeline = pipelineAsset;
            Debug.Log(k_LogPrefix + "Quality level '" + names[i] + "' -> " + k_PipelineAssetPath);
        }
        QualitySettings.SetQualityLevel(previousLevel, false);

        PlayerSettings.colorSpace = ColorSpace.Linear;

        AssetDatabase.SaveAssets();
        Debug.Log(k_LogPrefix + "Color space: " + PlayerSettings.colorSpace
                  + ", default pipeline: " + (GraphicsSettings.defaultRenderPipeline != null ? GraphicsSettings.defaultRenderPipeline.name : "none"));
    }

    static ScriptableRendererData CreateRendererData()
    {
        // Same path the "Create > Rendering > URP Asset (with Universal Renderer)" menu takes;
        // it is internal, so call it by reflection and fall back to the public API if it moves.
        var method = typeof(UniversalRenderPipelineAsset).GetMethod("CreateRendererAsset",
            BindingFlags.NonPublic | BindingFlags.Static);
        if (method != null)
        {
            return (ScriptableRendererData)method.Invoke(null,
                new object[] { k_RendererAssetPath, RendererType.UniversalRenderer, false, "Renderer" });
        }

        Debug.LogWarning(k_LogPrefix + "CreateRendererAsset not found; using LoadBuiltinRendererData instead.");
        var temp = UniversalRenderPipelineAsset.Create();
        var data = temp.LoadBuiltinRendererData(RendererType.UniversalRenderer);
        Object.DestroyImmediate(temp);
        AssetDatabase.MoveAsset(AssetDatabase.GetAssetPath(data), k_RendererAssetPath);
        return data;
    }

    // Runs the Built-in -> URP "Material" converter (materials whose shaders have a URP upgrader).
    // Materials on custom shaders have no upgrader and are reported and left as they are.
    public static void ConvertMaterials()
    {
        Converters.RunInBatchMode("BuiltInToURP", new List<string> { "Material" }, true);
        AssetDatabase.SaveAssets();
        ReportMaterials();
    }

    // Re-saves every asset under Assets/ and ProjectSettings/ in the current serialization format.
    // The 2017-era files are below Unity 6's minimum serialized version and ask for a re-save.
    // Prefabs that still reference deleted scripts cannot be saved and are left as they are.
    public static void ReserializeAssets()
    {
        var paths = new List<string>();
        foreach (var path in AssetDatabase.GetAllAssetPaths())
        {
            if (path.StartsWith("Assets/") || path.StartsWith("ProjectSettings/"))
                paths.Add(path);
        }

        AssetDatabase.ForceReserializeAssets(paths);
        AssetDatabase.SaveAssets();
        Debug.Log(k_LogPrefix + "Reserialized " + paths.Count + " assets under Assets/ and ProjectSettings/");
    }

    // Logs every material in Assets/ with its shader, flagging the ones that are not URP shaders.
    public static void ReportMaterials()
    {
        var urp = new StringBuilder();
        var nonUrp = new StringBuilder();
        int urpCount = 0, nonUrpCount = 0;

        foreach (var guid in AssetDatabase.FindAssets("t:Material", new[] { "Assets" }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
                continue;

            var shaderName = material.shader != null ? material.shader.name : "<missing>";
            var line = path + " | " + shaderName;
            if (IsUrpShader(shaderName))
            {
                urp.AppendLine(line);
                urpCount++;
            }
            else
            {
                nonUrp.AppendLine(line);
                nonUrpCount++;
            }
        }

        Debug.Log(k_LogPrefix + "MATERIALS ON URP SHADERS (" + urpCount + ")\n" + urp);
        Debug.Log(k_LogPrefix + "MATERIALS ON NON-URP SHADERS (" + nonUrpCount + ")\n" + nonUrp);
    }

    static bool IsUrpShader(string shaderName)
    {
        return shaderName.StartsWith("Universal Render Pipeline/")
               || shaderName.StartsWith("Shader Graphs/")
               || shaderName == "Toon"
               || shaderName.StartsWith("Toon ");
    }
}
