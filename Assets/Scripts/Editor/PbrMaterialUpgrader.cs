#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Автоматично додає реальний рельєф (Normal Maps + PBR Metallic/Smoothness) до всіх матеріалів у сцені
/// та в папці Assets/GeneratedAssets/Materials/, щоб миттєво прибрати «пластиковий ефект Roblox».
/// Після цього промінь ліхтарика й вечірнє сонце будуть підкреслювати кожну цеглину, шов плитки,
/// текстуру дерева, тріщини бетону та іржу на металі.
/// </summary>
public static class PbrMaterialUpgrader
{
    private const string NormalFolder = "Assets/GeneratedAssets/NormalMaps";

    [MenuItem("The Copy/16. ПРОКАЧАТИ ГРАФІКУ (Додати PBR Normal Maps + Рельєф на всі матеріали)")]
    public static void UpgradeAllMaterialsToPbr()
    {
        EnsureFolder("Assets", "GeneratedAssets");
        EnsureFolder("Assets/GeneratedAssets", "NormalMaps");

        HashSet<Material> targetMaterials = new HashSet<Material>();

        // 1. Збираємо всі збережені матеріали з Assets/GeneratedAssets/Materials
        if (AssetDatabase.IsValidFolder("Assets/GeneratedAssets/Materials"))
        {
            string[] guids = AssetDatabase.FindAssets("t:Material", new[] { "Assets/GeneratedAssets/Materials" });
            foreach (string g in guids)
            {
                Material m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(g));
                if (m != null) targetMaterials.Add(m);
            }
        }

        // 2. Також підхоплюємо всі матеріали на об'єктах активної сцени
        Renderer[] renderers = Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (Renderer r in renderers)
        {
            if (r == null) continue;
            foreach (Material m in r.sharedMaterials)
            {
                if (m != null) targetMaterials.Add(m);
            }
        }

        Dictionary<Texture2D, Texture2D> generatedNormals = new Dictionary<Texture2D, Texture2D>();
        int upgradedCount = 0;

        try
        {
            int idx = 0;
            foreach (Material mat in targetMaterials)
            {
                idx++;
                if (mat == null || mat.shader == null) continue;
                if (!mat.shader.name.Contains("Lit")) continue; // Пропускаємо Unlit, Skybox, Text

                // Пропускаємо скло, лампи й ЕПТ-екрани (вони не потребують грубого рельєфу)
                string lower = mat.name.ToLowerInvariant();
                if (lower.Contains("glass") || lower.Contains("lamp") || lower.Contains("crt") ||
                    lower.Contains("nav_") || lower.Contains("sign") || lower.Contains("puddle"))
                {
                    continue;
                }

                EditorUtility.DisplayProgressBar(
                    "PBR-прокачка матеріалів",
                    $"Генерація Normal Map: {mat.name} ({idx}/{targetMaterials.Count})",
                    idx / (float)Mathf.Max(1, targetMaterials.Count)
                );

                // Налаштовуємо фізичні параметри поверхні (Metallic / Smoothness / BumpStrength) за типом матеріалу
                GetPbrPreset(lower, out float metallic, out float smoothness, out float normalStrength, out float bumpScale);

                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);

                // Генеруємо Normal Map із базової текстури (або процедурного мікрошуму, якщо текстури немає)
                Texture2D srcTex = GetMainTexture(mat);
                Texture2D normalMap = null;

                if (srcTex != null)
                {
                    if (!generatedNormals.TryGetValue(srcTex, out normalMap))
                    {
                        normalMap = BuildAndSaveNormalMap(srcTex, mat.name, normalStrength);
                        if (normalMap != null) generatedNormals[srcTex] = normalMap;
                    }
                }
                else
                {
                    // Якщо матеріал однотонний — генеруємо легку мікрофактуру (штукатурка/метал/тканина)
                    normalMap = BuildMicroNoiseNormalMap(mat.name, normalStrength);
                }

                if (normalMap != null && mat.HasProperty("_BumpMap"))
                {
                    mat.EnableKeyword("_NORMALMAP");
                    mat.SetTexture("_BumpMap", normalMap);
                    if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", bumpScale);

                    // Синхронізуємо tiling Normal Map із tiling основної текстури
                    if (mat.HasProperty("_BaseMap"))
                    {
                        mat.SetTextureScale("_BumpMap", mat.GetTextureScale("_BaseMap"));
                    }

                    EditorUtility.SetDirty(mat);
                    upgradedCount++;
                }
            }
        }
        finally
        {
            EditorUtility.ClearProgressBar();
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log($"[PbrMaterialUpgrader] ГОТОВО! Прокачано {upgradedCount} матеріалів (додано Normal Maps + PBR Metallic/Smoothness). Увімкни SSAO в URP Renderer для максимального ефекту!");
    }


    [MenuItem("The Copy/17. ЗАСТОСУВАТИ СКАЧАНІ 2K PBR-ТЕКСТУРИ (із Assets/Textures/PBR)")]
    public static void ApplyDownloadedPbrTextures()
    {
        if (!AssetDatabase.IsValidFolder("Assets/Textures/PBR"))
        {
            Debug.LogError("[PbrMaterialUpgrader] Папку 'Assets/Textures/PBR' не знайдено!");
            return;
        }

        if (!AssetDatabase.IsValidFolder("Assets/GeneratedAssets/Materials"))
        {
            Debug.LogError("[PbrMaterialUpgrader] Папку 'Assets/GeneratedAssets/Materials' не знайдено! Спочатку запусти пункт 13.");
            return;
        }

        // Знаходимо скачані пари (Color + Normal) у папці Assets/Textures/PBR
        var conc42Color = FindTextureByKeywords("Assets/Textures/PBR", "concrete042", "color");
        var conc42Norm  = FindTextureByKeywords("Assets/Textures/PBR", "concrete042", "normal");

        var conc44Color = FindTextureByKeywords("Assets/Textures/PBR", "concrete044", "color");
        var conc44Norm  = FindTextureByKeywords("Assets/Textures/PBR", "concrete044", "normal");

        var tileColor   = FindTextureByKeywords("Assets/Textures/PBR", "worn_tile", "diff");
        var tileNorm    = FindTextureByKeywords("Assets/Textures/PBR", "worn_tile", "nor");

        var woodColor   = FindTextureByKeywords("Assets/Textures/PBR", "rough_wood", "diff");
        var woodNorm    = FindTextureByKeywords("Assets/Textures/PBR", "rough_wood", "nor");

        var leavesColor = FindTextureByKeywords("Assets/Textures/PBR", "forest_leaves", "diff");
        var leavesNorm  = FindTextureByKeywords("Assets/Textures/PBR", "forest_leaves", "nor");

        EnsureNormalMapImport(conc42Norm);
        EnsureNormalMapImport(conc44Norm);
        EnsureNormalMapImport(tileNorm);
        EnsureNormalMapImport(woodNorm);
        EnsureNormalMapImport(leavesNorm);

        string[] matGuids = AssetDatabase.FindAssets("t:Material", new[] { "Assets/GeneratedAssets/Materials" });
        int applied = 0;

        foreach (string g in matGuids)
        {
            string path = AssetDatabase.GUIDToAssetPath(g);
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null || mat.shader == null || !mat.shader.name.Contains("Lit")) continue;

            string n = mat.name.ToLowerInvariant();
            if (n.Contains("glass") || n.Contains("lamp") || n.Contains("crt") || n.Contains("nav_") || n.Contains("sign") || n.Contains("hazard") || n.Contains("puddle"))
                continue;

            // 1. Ліс / Трава / Земля (вулиця)
            if (n.Contains("grass") || n.Contains("moss") || n.Contains("dirt"))
            {
                if (AssignPbrPair(mat, leavesColor, leavesNorm, new Color(0.78f, 0.85f, 0.72f), 0.12f, 0.0f, 1.35f)) applied++;
            }
            // 2. Плитка (підлога лабораторій, медблок, санпропускник)
            else if (n.Contains("tile") || n.Contains("checker") || n.Contains("labfloor") || n.Contains("subfloor"))
            {
                if (AssignPbrPair(mat, tileColor, tileNorm, new Color(0.88f, 0.90f, 0.88f), 0.42f, 0.05f, 1.35f)) applied++;
            }
            // 3. Дерево (адміністрація, столи, ящики, дошки)
            else if (n.Contains("wood") || n.Contains("plank") || n.Contains("crate") || n.Contains("oak") || n.Contains("bark"))
            {
                Color tint = n.Contains("dark") ? new Color(0.65f, 0.55f, 0.48f) : new Color(0.92f, 0.86f, 0.80f);
                if (AssignPbrPair(mat, woodColor, woodNorm, tint, 0.22f, 0.0f, 1.35f)) applied++;
            }
            // 4. Темний бетон / асфальт / підлоги бункера
            else if (n.Contains("concretedark") || n.Contains("concretefloor") || n.Contains("asphalt") || n.Contains("darkconcrete"))
            {
                if (AssignPbrPair(mat, conc44Color, conc44Norm, new Color(0.76f, 0.78f, 0.78f), 0.28f, 0.0f, 1.45f)) applied++;
            }
            // 5. Бетонні стіни, бункер, корпуси, силоси
            else if (n.Contains("concrete") || n.Contains("bunker") || n.Contains("silo") || n.Contains("wallupper") || n.Contains("walllower"))
            {
                Color tint = n.Contains("lower") ? new Color(0.55f, 0.68f, 0.64f) : new Color(0.86f, 0.87f, 0.84f);
                if (AssignPbrPair(mat, conc42Color, conc42Norm, tint, 0.20f, 0.0f, 1.45f)) applied++;
            }
        }

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log($"[PbrMaterialUpgrader] УСПІХ! Скачані 2K PBR-текстури автоматично застосовано до {applied} матеріалів! Натисни Ctrl+S.");
    }

    private static Texture2D FindTextureByKeywords(string folder, string kw1, string kw2)
    {
        string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { folder });
        foreach (string g in guids)
        {
            string p = AssetDatabase.GUIDToAssetPath(g);
            string fn = Path.GetFileName(p).ToLowerInvariant();
            if (fn.Contains(kw1) && fn.Contains(kw2))
            {
                return AssetDatabase.LoadAssetAtPath<Texture2D>(p);
            }
        }
        return null;
    }

    private static void EnsureNormalMapImport(Texture2D tex)
    {
        if (tex == null) return;
        string path = AssetDatabase.GetAssetPath(tex);
        TextureImporter imp = AssetImporter.GetAtPath(path) as TextureImporter;
        if (imp != null && imp.textureType != TextureImporterType.NormalMap)
        {
            imp.textureType = TextureImporterType.NormalMap;
            imp.wrapMode = TextureWrapMode.Repeat;
            imp.SaveAndReimport();
        }
    }

    private static bool AssignPbrPair(Material mat, Texture2D colorTex, Texture2D normTex, Color tint, float smoothness, float metallic, float bumpScale)
    {
        if (colorTex == null && normTex == null) return false;

        Vector2 tiling = mat.HasProperty("_BaseMap") ? mat.GetTextureScale("_BaseMap") : mat.mainTextureScale;
        if (tiling.x < 0.1f) tiling = Vector2.one;

        if (colorTex != null)
        {
            mat.mainTexture = colorTex;
            mat.mainTextureScale = tiling;
            if (mat.HasProperty("_BaseMap"))
            {
                mat.SetTexture("_BaseMap", colorTex);
                mat.SetTextureScale("_BaseMap", tiling);
            }
        }

        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", tint);
        mat.color = tint;

        if (normTex != null && mat.HasProperty("_BumpMap"))
        {
            mat.EnableKeyword("_NORMALMAP");
            mat.SetTexture("_BumpMap", normTex);
            mat.SetTextureScale("_BumpMap", tiling);
            if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", bumpScale);
        }

        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);

        EditorUtility.SetDirty(mat);
        return true;
    }

    private static void GetPbrPreset(string matNameLower, out float metallic, out float smoothness, out float normalStrength, out float bumpScale)
    {
        if (matNameLower.Contains("metal") || matNameLower.Contains("iron") || matNameLower.Contains("steel") || matNameLower.Contains("shutter"))
        {
            metallic = 0.78f;
            smoothness = 0.44f;
            normalStrength = 3.2f;
            bumpScale = 1.15f;
        }
        else if (matNameLower.Contains("rust") || matNameLower.Contains("copper") || matNameLower.Contains("brass") || matNameLower.Contains("pipe"))
        {
            metallic = 0.62f;
            smoothness = 0.34f;
            normalStrength = 4.0f;
            bumpScale = 1.35f;
        }
        else if (matNameLower.Contains("brick"))
        {
            metallic = 0.0f;
            smoothness = 0.14f;
            normalStrength = 5.5f;
            bumpScale = 1.65f;
        }
        else if (matNameLower.Contains("tile") || matNameLower.Contains("checker"))
        {
            metallic = 0.05f;
            smoothness = 0.62f;
            normalStrength = 3.6f;
            bumpScale = 1.25f;
        }
        else if (matNameLower.Contains("wood") || matNameLower.Contains("plank") || matNameLower.Contains("crate") || matNameLower.Contains("oak"))
        {
            metallic = 0.0f;
            smoothness = 0.24f;
            normalStrength = 3.8f;
            bumpScale = 1.25f;
        }
        else if (matNameLower.Contains("foam"))
        {
            metallic = 0.0f;
            smoothness = 0.04f;
            normalStrength = 6.0f;
            bumpScale = 1.85f;
        }
        else if (matNameLower.Contains("concrete") || matNameLower.Contains("bunker") || matNameLower.Contains("asphalt") || matNameLower.Contains("wall"))
        {
            metallic = 0.0f;
            smoothness = 0.18f;
            normalStrength = 4.2f;
            bumpScale = 1.45f;
        }
        else
        {
            metallic = 0.08f;
            smoothness = 0.25f;
            normalStrength = 2.6f;
            bumpScale = 1.0f;
        }
    }

    private static Texture2D GetMainTexture(Material mat)
    {
        if (mat.HasProperty("_BaseMap") && mat.GetTexture("_BaseMap") is Texture2D baseTex)
            return baseTex;
        return mat.mainTexture as Texture2D;
    }

    /// <summary>
    /// Генерує справжню Normal Map за фільтром Собеля (Sobel) із дифузної текстури та імпортує її як NormalMap.
    /// </summary>
    private static Texture2D BuildAndSaveNormalMap(Texture2D src, string matName, float strength)
    {
        Texture2D readable = MakeReadableCopy(src);
        if (readable == null) return null;

        int w = readable.width;
        int h = readable.height;
        Color[] pixels = readable.GetPixels();
        Object.DestroyImmediate(readable);

        float[] height = new float[w * h];
        for (int i = 0; i < pixels.Length; i++)
        {
            height[i] = pixels[i].grayscale;
        }

        Texture2D normTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        Color[] normPixels = new Color[w * h];

        for (int y = 0; y < h; y++)
        {
            int ym = (y - 1 + h) % h;
            int yp = (y + 1) % h;

            for (int x = 0; x < w; x++)
            {
                int xm = (x - 1 + w) % w;
                int xp = (x + 1) % w;

                float tl = height[yp * w + xm];
                float t  = height[yp * w + x];
                float tr = height[yp * w + xp];
                float l  = height[y  * w + xm];
                float r  = height[y  * w + xp];
                float bl = height[ym * w + xm];
                float b  = height[ym * w + x];
                float br = height[ym * w + xp];

                float dX = (tr + 2f * r + br) - (tl + 2f * l + bl);
                float dY = (bl + 2f * b + br) - (tl + 2f * t + tr);

                Vector3 n = new Vector3(-dX * strength, -dY * strength, 1.0f).normalized;
                normPixels[y * w + x] = new Color(n.x * 0.5f + 0.5f, n.y * 0.5f + 0.5f, n.z * 0.5f + 0.5f, 1f);
            }
        }

        normTex.SetPixels(normPixels);
        normTex.Apply();

        return SaveAsNormalMapAsset(normTex, $"{Sanitize(matName)}_Normal");
    }

    private static Texture2D BuildMicroNoiseNormalMap(string matName, float strength)
    {
        int size = 128;
        Texture2D tmp = new Texture2D(size, size, TextureFormat.RGBA32, false);
        float seed = (matName.GetHashCode() & 0xFF) * 0.17f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float n1 = Mathf.PerlinNoise(x * 0.14f + seed, y * 0.14f + seed);
                float n2 = Mathf.PerlinNoise(x * 0.42f + seed, y * 0.42f + seed) * 0.4f;
                float v = Mathf.Clamp01(n1 * 0.7f + n2 * 0.3f);
                tmp.SetPixel(x, y, new Color(v, v, v, 1f));
            }
        }
        tmp.Apply();

        Texture2D result = BuildAndSaveNormalMap(tmp, matName + "_Micro", strength * 0.7f);
        Object.DestroyImmediate(tmp);
        return result;
    }

    private static Texture2D SaveAsNormalMapAsset(Texture2D normTex, string fileBase)
    {
        byte[] png = normTex.EncodeToPNG();
        Object.DestroyImmediate(normTex);
        if (png == null || png.Length == 0) return null;

        string path = $"{NormalFolder}/{fileBase}.png";
        File.WriteAllBytes(path, png);
        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);

        TextureImporter imp = AssetImporter.GetAtPath(path) as TextureImporter;
        if (imp != null)
        {
            imp.textureType = TextureImporterType.NormalMap;
            imp.wrapMode = TextureWrapMode.Repeat;
            imp.mipmapEnabled = true;
            imp.SaveAndReimport();
        }

        return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
    }

    private static Texture2D MakeReadableCopy(Texture2D src)
    {
        RenderTexture rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(src, rt);
        RenderTexture prev = RenderTexture.active;
        RenderTexture.active = rt;

        Texture2D copy = new Texture2D(src.width, src.height, TextureFormat.RGBA32, false);
        copy.ReadPixels(new Rect(0, 0, src.width, src.height), 0, 0);
        copy.Apply();

        RenderTexture.active = prev;
        RenderTexture.ReleaseTemporary(rt);
        return copy;
    }

    private static void EnsureFolder(string parent, string child)
    {
        if (!AssetDatabase.IsValidFolder($"{parent}/{child}"))
            AssetDatabase.CreateFolder(parent, child);
    }

    private static string Sanitize(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(' ', '_').Replace('.', '_');
    }
}
#endif