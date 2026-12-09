using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace UnityChanLive.EditorTools
{
    /// <summary>
    /// Converts the original Candy Rock Star character materials, which use custom
    /// Built-in Render Pipeline shaders ("UnityChan/*"), to the Unity Toon Shader
    /// (UTS3, shader "Toon/Toon") so that the character renders in URP and reacts
    /// to every stage light, not only the main directional light.
    ///
    /// The mapping follows the original shaders:
    ///   diffuse + shadow tint      -> Base / 1st / 2nd shade
    ///   specular mask (RGB)        -> High Color with mask
    ///   sphere-map reflection      -> MatCap (ENV2) with the same mask
    ///   rim light                  -> Rim Light, light-direction masked
    ///   inverted-hull outline pass -> UTS outline pass (SRPDefaultUnlit)
    ///   "- Transparent" overlays   -> Trans-clipping, no depth write, fixed queue
    ///
    /// Run from the menu (Live/Setup/...) or in batch mode with
    ///   -executeMethod UnityChanLive.EditorTools.CharacterMaterialConverter.ConvertAll
    /// It is safe to run more than once.
    /// </summary>
    public static class CharacterMaterialConverter
    {
        const string MaterialFolder = "Assets/UnityChan/CandyRockStar/Materials";
        const string ToonShaderName = "Toon/Toon";
        const string OutlinePass = "SRPDefaultUnlit";
        const string ShadowCasterPass = "ShadowCaster";

        enum Kind { Clothing, ClothingDoubleSided, Skin, Eye, Overlay }

        // Fallback when a material has already been converted (its shader is "Toon/Toon").
        static readonly Dictionary<string, Kind> KindByMaterialName = new Dictionary<string, Kind>
        {
            { "Effector", Kind.Clothing },
            { "body", Kind.ClothingDoubleSided },
            { "hair", Kind.ClothingDoubleSided },
            { "face", Kind.Skin },
            { "skin", Kind.Skin },
            { "eyebase", Kind.Eye },
            { "eye_L1", Kind.Overlay },
            { "eye_R1", Kind.Overlay },
            { "eyeline", Kind.Overlay },
            { "mat_cheek", Kind.Overlay },
            { "body_trans", Kind.Overlay },
        };

        // Draw order of the overlays on top of the face, as in the original shaders
        // (Eye: Geometry+1, Eyelash: Geometry+2, Blush: Geometry+3).
        static readonly Dictionary<string, int> OverlayQueueByMaterialName = new Dictionary<string, int>
        {
            { "eye_L1", 2001 },
            { "eye_R1", 2001 },
            { "eyeline", 2002 },
            { "mat_cheek", 2003 },
            { "body_trans", 2003 },
        };

        struct Source
        {
            public Kind kind;
            public Texture mainTex;
            public Texture normalMap;
            public Texture specularMask;
            public Texture envMap;
            public Color color;
            public Color shadowColor;
            public float edgeThickness;
        }

        [MenuItem("Live/Setup/Convert Unity-chan Materials to Toon Shader")]
        public static void ConvertAll()
        {
            var toon = Shader.Find(ToonShaderName);
            if (toon == null)
            {
                Debug.LogError("[Live] Shader \"" + ToonShaderName + "\" was not found. Install com.unity.toonshader first.");
                return;
            }

            var guids = AssetDatabase.FindAssets("t:Material", new[] { MaterialFolder });
            var converted = 0;
            foreach (var guid in guids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var material = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (material == null) continue;

                Source source;
                if (!TryReadSource(material, out source))
                {
                    Debug.LogWarning("[Live] Skipped " + path + " (shader " + material.shader.name + ")");
                    continue;
                }

                FixTextureImport(source.normalMap, TextureImporterType.NormalMap, true);
                FixTextureImport(source.specularMask, TextureImporterType.Default, false);

                material.shader = toon;
                Apply(material, source);
                EditorUtility.SetDirty(material);
                converted++;
                Debug.Log("[Live] Converted " + path + " as " + source.kind);
            }

            AssetDatabase.SaveAssets();
            Debug.Log("[Live] Character material conversion finished: " + converted + " material(s).");
        }

        static bool TryReadSource(Material m, out Source s)
        {
            s = new Source();
            var shaderName = m.shader != null ? m.shader.name : "";

            if (shaderName == "UnityChan/Clothing" || shaderName == "UnityChan/Hair") s.kind = Kind.Clothing;
            else if (shaderName == "UnityChan/Clothing - Double-sided" || shaderName == "UnityChan/Hair - Double-sided") s.kind = Kind.ClothingDoubleSided;
            else if (shaderName == "UnityChan/Skin") s.kind = Kind.Skin;
            else if (shaderName == "UnityChan/Eye") s.kind = Kind.Eye;
            else if (shaderName.StartsWith("UnityChan/") && shaderName.EndsWith("- Transparent")) s.kind = Kind.Overlay;
            else if (shaderName == ToonShaderName && KindByMaterialName.ContainsKey(m.name)) s.kind = KindByMaterialName[m.name];
            else return false;

            // On a second run the original properties are still in the saved property block.
            s.mainTex = GetTexture(m, "_MainTex");
            s.normalMap = GetTexture(m, "_NormalMapSampler") ?? GetTexture(m, "_NormalMap");
            s.specularMask = GetTexture(m, "_SpecularReflectionSampler") ?? GetTexture(m, "_Set_HighColorMask");
            s.envMap = GetTexture(m, "_EnvMapSampler") ?? GetTexture(m, "_MatCap_Sampler");
            s.color = GetColor(m, "_Color", Color.white);
            s.shadowColor = GetColor(m, "_ShadowColor", new Color(0.8f, 0.8f, 1f, 1f));
            s.edgeThickness = GetFloat(m, "_EdgeThickness", 0.5f);
            return true;
        }

        static void Apply(Material m, Source s)
        {
            var isOverlay = s.kind == Kind.Overlay;
            var hasOutline = s.kind == Kind.Clothing || s.kind == Kind.ClothingDoubleSided || s.kind == Kind.Skin;
            var isDetailed = s.kind == Kind.Clothing || s.kind == Kind.ClothingDoubleSided;

            // Workflow: three-color toon (base, 1st shade, 2nd shade).
            SetFloat(m, "_utsTechnique", 0);
            m.DisableKeyword("_SHADINGGRADEMAP");
            SetFloat(m, "_isUnityToonshader", 1);

            // Base color. The original shadow is the diffuse tinted by _ShadowColor.
            SetTexture(m, "_MainTex", s.mainTex);
            SetTexture(m, "_BaseMap", s.mainTex);
            SetColor(m, "_BaseColor", s.color);
            SetColor(m, "_Color", s.color);
            SetFloat(m, "_Use_BaseAs1st", 1);
            SetFloat(m, "_Use_1stAs2nd", 1);
            var firstShade = Color.Lerp(Color.white, s.shadowColor, 0.75f);
            var secondShade = Color.Lerp(Color.white, s.shadowColor * 0.85f, 1.0f);
            var baseStep = 0.55f;
            var baseFeather = 0.05f;
            var receiveShadows = !isOverlay;
            if (s.kind == Kind.Eye || isOverlay)
            {
                // Eyes and overlays should never go dark.
                firstShade = Color.Lerp(Color.white, s.shadowColor, 0.4f);
                secondShade = firstShade;
            }
            else if (s.kind == Kind.Skin)
            {
                // Faces read best with a light, soft shade and no self-shadowing:
                // cast shadows on the face produce hard, faceted shapes.
                firstShade = Color.Lerp(Color.white, s.shadowColor, 0.5f);
                secondShade = firstShade;
                baseStep = 0.4f;
                baseFeather = 0.3f;
                receiveShadows = false;
            }
            firstShade.a = 1; secondShade.a = 1;
            SetColor(m, "_1st_ShadeColor", firstShade);
            SetColor(m, "_2nd_ShadeColor", secondShade);
            SetFloat(m, "_BaseColor_Step", baseStep);
            SetFloat(m, "_BaseShade_Feather", baseFeather);
            SetFloat(m, "_ShadeColor_Step", 0.2f);
            SetFloat(m, "_1st2nd_Shades_Feather", 0.1f);
            SetFloat(m, "_1st_ShadeColor_Step", baseStep);
            SetFloat(m, "_1st_ShadeColor_Feather", baseFeather);
            SetFloat(m, "_2nd_ShadeColor_Step", 0.2f);
            SetFloat(m, "_2nd_ShadeColor_Feather", 0.1f);
            SetFloat(m, "_Set_SystemShadowsToBase", receiveShadows ? 1 : 0);
            SetFloat(m, "_Tweak_SystemShadowsLevel", 0);
            SetFloat(m, "_GI_Intensity", 0.5f);

            // Normal map (clothing and hair only).
            if (isDetailed && s.normalMap != null)
            {
                SetTexture(m, "_NormalMap", s.normalMap);
                SetFloat(m, "_BumpScale", 1);
                SetFloat(m, "_Is_NormalMapToBase", 1);
                SetFloat(m, "_Is_NormalMapToHighColor", 1);
                SetFloat(m, "_Is_NormalMapToRimLight", 1);
            }
            else
            {
                SetTexture(m, "_NormalMap", null);
                SetFloat(m, "_Is_NormalMapToBase", 0);
                SetFloat(m, "_Is_NormalMapToHighColor", 0);
                SetFloat(m, "_Is_NormalMapToRimLight", 0);
            }

            // Specular -> High Color, masked by the green channel of the spec texture.
            if (isDetailed && s.specularMask != null)
            {
                SetColor(m, "_HighColor", new Color(0.5f, 0.5f, 0.5f, 1));
                SetFloat(m, "_HighColor_Power", 0.25f);
                SetFloat(m, "_Is_SpecularToHighColor", 1);
                SetFloat(m, "_Is_BlendAddToHiColor", 1);
                SetFloat(m, "_Is_LightColor_HighColor", 1);
                SetTexture(m, "_Set_HighColorMask", s.specularMask);
            }
            else
            {
                SetColor(m, "_HighColor", Color.black);
                SetFloat(m, "_HighColor_Power", 0);
                SetTexture(m, "_Set_HighColorMask", null);
            }

            // Sphere-map reflection -> MatCap.
            var useMatCap = isDetailed && s.envMap != null;
            SetFloat(m, "_MatCap", useMatCap ? 1 : 0);
            if (useMatCap)
            {
                SetTexture(m, "_MatCap_Sampler", s.envMap);
                SetColor(m, "_MatCapColor", new Color(0.35f, 0.35f, 0.35f, 1));
                SetFloat(m, "_Is_BlendAddToMatCap", 1);
                SetFloat(m, "_Is_LightColor_MatCap", 1);
                SetTexture(m, "_Set_MatcapMask", s.specularMask);
            }

            // Rim light on the lit side, tinted by the light color.
            SetFloat(m, "_RimLight", isOverlay ? 0 : 1);
            SetColor(m, "_RimLightColor", new Color(0.5f, 0.5f, 0.5f, 1));
            SetFloat(m, "_Is_LightColor_RimLight", 1);
            SetFloat(m, "_RimLight_Power", 0.3f);
            SetFloat(m, "_RimLight_InsideMask", 0.0001f);
            SetFloat(m, "_LightDirection_MaskOn", 1);
            SetFloat(m, "_Tweak_LightDirection_MaskLevel", 0.1f);

            // No emission on the character for now.
            SetFloat(m, "_EMISSIVE", 0);
            m.EnableKeyword("_EMISSIVE_SIMPLE");
            m.DisableKeyword("_EMISSIVE_ANIMATION");
            SetColor(m, "_Emissive_Color", Color.black);

            // Culling.
            SetFloat(m, "_CullMode", s.kind == Kind.ClothingDoubleSided ? 0 : 2);

            // Stencil off.
            SetFloat(m, "_StencilMode", 0);
            SetFloat(m, "_StencilComp", 0);
            SetFloat(m, "_StencilOpPass", 0);
            SetFloat(m, "_StencilOpFail", 0);

            // Outline.
            SetFloat(m, "_OUTLINE", 0);
            m.EnableKeyword("_OUTLINE_NML");
            m.DisableKeyword("_OUTLINE_POS");
            // The original outline is 0.8 x diffuse^2; UTS gives _Outline_Color x base^2.
            // Width is in model units (meters here) x 0.001.
            SetFloat(m, "_Outline_Width", s.edgeThickness * 2.4f);
            SetColor(m, "_Outline_Color", new Color(0.8f, 0.75f, 0.8f, 1));
            SetFloat(m, "_Is_BlendBaseColor", 1);
            // The URP outline pass has no main light color and would fall back to
            // ambient x _Unlit_Intensity (0), giving pure black, so ignore light color.
            SetFloat(m, "_Is_LightColor_Outline", 0);
            SetFloat(m, "_Farthest_Distance", 100);
            SetFloat(m, "_Nearest_Distance", 0.5f);
            SetFloat(m, "_SPRDefaultUnlitColorMask", 15);
            SetFloat(m, "_SRPDefaultUnlitColMode", 1);
            m.SetShaderPassEnabled(OutlinePass, hasOutline);

            // Transparency and clipping. Keyword handling mirrors UTS3GUI.ApplyClippingMode.
            m.DisableKeyword("_IS_TRANSCLIPPING_OFF");
            m.DisableKeyword("_IS_TRANSCLIPPING_ON");
            if (isOverlay)
            {
                SetFloat(m, "_TransparentEnabled", 1);
                SetFloat(m, "_ClippingMode", 2); // Trans-clipping
                SetFloat(m, "_IsBaseMapAlphaAsClippingMask", 1);
                // Level 1 disables the alpha < 0.5 discard, so soft overlays such as the
                // blush stay visible and blend like the original alpha-blended shaders.
                SetFloat(m, "_Clipping_Level", 1);
                SetFloat(m, "_Tweak_transparency", 0);
                SetFloat(m, "_ZWriteMode", 0);
                SetFloat(m, "_ZOverDrawMode", 0);
                m.DisableKeyword("_IS_CLIPPING_OFF");
                m.DisableKeyword("_IS_CLIPPING_MODE");
                m.EnableKeyword("_IS_CLIPPING_TRANSMODE");
                m.DisableKeyword("_IS_OUTLINE_CLIPPING_NO");
                m.EnableKeyword("_IS_OUTLINE_CLIPPING_YES");
                m.DisableKeyword("_MatCap");
                m.SetShaderPassEnabled(ShadowCasterPass, false);

                int queue;
                SetFloat(m, "_AutoRenderQueue", 0);
                m.renderQueue = OverlayQueueByMaterialName.TryGetValue(m.name, out queue) ? queue : 2003;
                m.SetOverrideTag("RenderType", "Transparent");
                m.SetOverrideTag("IgnoreProjection", "True");
            }
            else
            {
                SetFloat(m, "_TransparentEnabled", 0);
                SetFloat(m, "_ClippingMode", 0);
                SetFloat(m, "_IsBaseMapAlphaAsClippingMask", 0);
                SetFloat(m, "_ZWriteMode", 1);
                SetFloat(m, "_ZOverDrawMode", 0);
                m.EnableKeyword("_IS_CLIPPING_OFF");
                m.DisableKeyword("_IS_CLIPPING_MODE");
                m.DisableKeyword("_IS_CLIPPING_TRANSMODE");
                m.EnableKeyword("_IS_OUTLINE_CLIPPING_NO");
                m.DisableKeyword("_IS_OUTLINE_CLIPPING_YES");
                if (useMatCap) m.EnableKeyword("_MatCap"); else m.DisableKeyword("_MatCap");
                m.SetShaderPassEnabled(ShadowCasterPass, true);

                SetFloat(m, "_AutoRenderQueue", 1);
                m.renderQueue = -1;
                m.SetOverrideTag("RenderType", "Opaque");
                m.SetOverrideTag("IgnoreProjection", "False");
            }

            m.DisableKeyword("_IS_ANGELRING_ON");
            SetFloat(m, "_AngelRing", 0);
        }

        static void FixTextureImport(Texture texture, TextureImporterType type, bool sRGBIgnored)
        {
            if (texture == null) return;
            var path = AssetDatabase.GetAssetPath(texture);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null) return;

            var changed = false;
            if (importer.textureType != type) { importer.textureType = type; changed = true; }
            // Masks and normal maps hold data, not color: sample them linearly.
            if (type == TextureImporterType.Default && importer.sRGBTexture) { importer.sRGBTexture = false; changed = true; }
            if (changed) importer.SaveAndReimport();
        }

        static Texture GetTexture(Material m, string name)
        {
            return m.HasProperty(name) ? m.GetTexture(name) : FindSavedTexture(m, name);
        }

        // Reads a property that the current shader does not declare from the material's saved data.
        static Texture FindSavedTexture(Material m, string name)
        {
            var so = new SerializedObject(m);
            var texEnvs = so.FindProperty("m_SavedProperties.m_TexEnvs");
            if (texEnvs == null) return null;
            for (var i = 0; i < texEnvs.arraySize; i++)
            {
                var entry = texEnvs.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative("first").stringValue == name)
                    return entry.FindPropertyRelative("second.m_Texture").objectReferenceValue as Texture;
            }
            return null;
        }

        static Color GetColor(Material m, string name, Color fallback)
        {
            return m.HasProperty(name) ? m.GetColor(name) : fallback;
        }

        static float GetFloat(Material m, string name, float fallback)
        {
            return m.HasProperty(name) ? m.GetFloat(name) : fallback;
        }

        static void SetFloat(Material m, string name, float value)
        {
            if (m.HasProperty(name)) m.SetFloat(name, value);
        }

        static void SetColor(Material m, string name, Color value)
        {
            if (m.HasProperty(name)) m.SetColor(name, value);
        }

        static void SetTexture(Material m, string name, Texture value)
        {
            if (m.HasProperty(name)) m.SetTexture(name, value);
        }
    }
}
