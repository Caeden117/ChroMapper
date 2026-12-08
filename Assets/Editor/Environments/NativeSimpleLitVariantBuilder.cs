using System.Linq;
using Beatmap.Appearances;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public sealed class NativeSimpleLitVariantBuilder : IPreprocessBuildWithReport
{
    private const string KeywordsPath = "Assets/_Graphics/Shaders/ShaderLibrary/NativeSimpleLitVariants.json";
    public const string VariantsPath = "Assets/_Graphics/Shaders/ShaderLibrary/NativeSimpleLitVariants.asset";
    private const string AppearancePath = "Assets/__Scripts/Beatmap/Appearances/GeometryAppearanceSO.asset";
    private const string UpdateMenu = "Environment/Update Native SimpleLit Variants";
    public int callbackOrder => 0;

    public void OnPreprocessBuild(BuildReport report) => ValidateVariants();

    public static void ValidateVariants()
    {
        var keywords = AssetDatabase.LoadAssetAtPath<TextAsset>(KeywordsPath);
        var variants = AssetDatabase.LoadAssetAtPath<NativeShaderVariantSeeds>(VariantsPath);
        var appearance = AssetDatabase.LoadAssetAtPath<GeometryAppearanceSO>(AppearancePath);
        var shader = Shader.Find("ChroMapper/Lit");
        if (keywords == null || variants == null || appearance == null || shader == null)
            throw InvalidSeeds("The keyword catalog, seed asset, appearance asset, or Lit shader is missing.");

        using var serialized = new SerializedObject(appearance);
        if (serialized.FindProperty("nativeSimpleLitKeywords").objectReferenceValue != keywords
            || serialized.FindProperty("nativeSimpleLitVariants").objectReferenceValue != variants)
        {
            throw InvalidSeeds("The appearance asset does not reference the native SimpleLit catalog and seeds.");
        }

        var nativeVariants = new NativeShaderVariants(keywords.text).GetVariants();
        if (variants.Materials == null || variants.Materials.Length != nativeVariants.Length)
            throw InvalidSeeds("The seed count differs from the native SimpleLit catalog.");

        for (var index = 0; index < nativeVariants.Length; index++)
        {
            var material = variants.Materials[index];
            if (material == null || material.shader != shader || !material.enableInstancing
                || !GetPortedKeywords(shader, nativeVariants[index]).ToHashSet().SetEquals(material.shaderKeywords))
            {
                throw InvalidSeeds($"The native SimpleLit material seed at index {index} is stale.");
            }
        }
    }

    private static BuildFailedException InvalidSeeds(string reason) => new($"{reason} Run {UpdateMenu} and save the generated assets.");

    [MenuItem(UpdateMenu)]
    public static void UpdateVariants()
    {
        var keywords = AssetDatabase.LoadAssetAtPath<TextAsset>(KeywordsPath);
        var catalog = new NativeShaderVariants(keywords.text);
        var variants = AssetDatabase.LoadAssetAtPath<NativeShaderVariantSeeds>(VariantsPath);
        if (variants == null)
        {
            variants = ScriptableObject.CreateInstance<NativeShaderVariantSeeds>();
            AssetDatabase.CreateAsset(variants, VariantsPath);
        }
        var shader = Shader.Find("ChroMapper/Lit");
        var nativeVariants = catalog.GetVariants();
        var materials = AssetDatabase.LoadAllAssetsAtPath(VariantsPath).OfType<Material>().ToList();
        while (materials.Count < nativeVariants.Length)
        {
            var material = new Material(shader) { name = "Native SimpleLit " + materials.Count };
            AssetDatabase.AddObjectToAsset(material, variants);
            materials.Add(material);
        }
        for (var index = 0; index < nativeVariants.Length; index++)
        {
            materials[index].shader = shader;
            materials[index].shaderKeywords = GetPortedKeywords(shader, nativeVariants[index]).ToArray();
            materials[index].enableInstancing = true;
            EditorUtility.SetDirty(materials[index]);
        }
        for (var index = materials.Count - 1; index >= nativeVariants.Length; index--)
        {
            Object.DestroyImmediate(materials[index], true);
            materials.RemoveAt(index);
        }
        variants.Materials = materials.ToArray();
        EditorUtility.SetDirty(variants);
        AssetDatabase.SaveAssetIfDirty(variants);

        // The appearance asset retains this collection in player builds, including the empty native fallback.
        var appearance = AssetDatabase.LoadAssetAtPath<GeometryAppearanceSO>(AppearancePath);
        using var serialized = new SerializedObject(appearance);
        serialized.FindProperty("nativeSimpleLitKeywords").objectReferenceValue = keywords;
        serialized.FindProperty("nativeSimpleLitVariants").objectReferenceValue = variants;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssetIfDirty(appearance);
    }

    private static System.Collections.Generic.IEnumerable<string> GetPortedKeywords(Shader shader, string[] nativeKeywords) =>
        nativeKeywords
            .Select(keyword => GeometryAppearanceSO.CanonicalizeKeyword(keyword, GeometryAppearanceSO.ShaderType.Standard))
            .Where(keyword => shader.keywordSpace.FindKeyword(keyword).isValid)
            .Distinct();
}
