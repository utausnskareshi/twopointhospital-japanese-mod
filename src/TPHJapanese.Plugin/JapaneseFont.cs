using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore;
using UnityEngine.TextCore.LowLevel;

namespace TPHJapanese
{
    /// <summary>
    /// Creates a dynamic TextMeshPro font asset from the bundled Japanese font file and
    /// puts it in front of the fallback chains while Japanese is the active language.
    /// Latin text keeps using the game's own fonts; only Japanese characters come from
    /// the bundled font, so they are drawn with Japanese (not Chinese) glyph shapes.
    /// </summary>
    internal static class JapaneseFont
    {
        internal const string BundledFile = "NotoSansJP-Bold.otf";

        /// <summary>Largest line height, in multiples of the letter size.</summary>
        private const float MaximumLineHeight = 1.4f;

        private static TMP_FontAsset _font;
        private static bool _failed;
        private static bool _active;
        private static readonly List<TMP_FontAsset> ModifiedFonts = new List<TMP_FontAsset>();

        internal static TMP_FontAsset Font => _font;

        internal static void SetActive(bool active)
        {
            if (active == _active)
            {
                if (active)
                {
                    AttachToLoadedFonts();
                }
                return;
            }
            if (active)
            {
                if (!EnsureCreated())
                {
                    return;
                }
                List<TMP_FontAsset> global = TMP_Settings.fallbackFontAssets;
                if (global != null && !global.Contains(_font))
                {
                    global.Insert(0, _font);
                }
                AttachToLoadedFonts();
                _active = true;
            }
            else
            {
                if (_font != null)
                {
                    TMP_Settings.fallbackFontAssets?.Remove(_font);
                    foreach (TMP_FontAsset fa in ModifiedFonts)
                    {
                        if (fa != null)
                        {
                            fa.fallbackFontAssetTable?.Remove(_font);
                        }
                    }
                }
                ModifiedFonts.Clear();
                _active = false;
            }
            RedrawLabels();
        }

        /// <summary>
        /// A label is only drawn again when its text changes. Names given by the player stay
        /// the same in all languages: without this they would keep the letters of the other font.
        /// </summary>
        private static void RedrawLabels()
        {
            foreach (TMP_Text label in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
            {
                label.SetAllDirty();
            }
        }

        /// <summary>
        /// Inserts the Japanese font at the front of the fallback table of every loaded
        /// non-CJK font asset, so that a CJK font further down a chain (with Chinese glyph
        /// shapes) is never chosen for Japanese text.
        /// </summary>
        private static void AttachToLoadedFonts()
        {
            if (_font == null)
            {
                return;
            }
            foreach (TMP_FontAsset fa in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                if (fa == null || fa == _font || ModifiedFonts.Contains(fa) || IsCjkFont(fa))
                {
                    continue;
                }
                if (fa.fallbackFontAssetTable == null)
                {
                    fa.fallbackFontAssetTable = new List<TMP_FontAsset>();
                }
                if (!fa.fallbackFontAssetTable.Contains(_font))
                {
                    fa.fallbackFontAssetTable.Insert(0, _font);
                }
                ModifiedFonts.Add(fa);
            }
        }

        private static bool IsCjkFont(TMP_FontAsset fa)
        {
            string n = fa.name ?? string.Empty;
            return n.IndexOf("CJK", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("SharedFallbackAsian", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool EnsureCreated()
        {
            if (_font != null)
            {
                return true;
            }
            if (_failed)
            {
                return false;
            }
            try
            {
                string path = Path.Combine(Path.Combine(Plugin.PluginDir, "fonts"), Plugin.FontFile.Value);
                if (!File.Exists(path))
                {
                    throw new FileNotFoundException("Japanese font file not found", path);
                }
                if (Plugin.FontFile.Value == BundledFile && !HasHash(path, BuildInfo.FontSha256))
                {
                    // TextMeshPro would add a new texture for each letter that it cannot draw.
                    throw new InvalidDataException("The Japanese font file is damaged: " + path);
                }

                var font = new UnityEngine.Font(path)
                {
                    name = Path.GetFileNameWithoutExtension(path),
                    hideFlags = HideFlags.DontUnloadUnusedAsset,
                };

                EnsureMobileSdfShader();

                TMP_FontAsset asset = TMP_FontAsset.CreateFontAsset(font,
                    Mathf.Clamp(Plugin.FontSamplingSize.Value, 16, 128),
                    Mathf.Clamp(Plugin.FontPadding.Value, 2, 16),
                    GlyphRenderMode.SDFAA_HINTED, 2048, 2048,
                    AtlasPopulationMode.Dynamic, false);
                if (asset == null)
                {
                    throw new InvalidOperationException("TMP_FontAsset.CreateFontAsset returned null for " + path);
                }

                asset.name = font.name + " SDF (TPHJapanese)";
                asset.hideFlags = HideFlags.DontUnloadUnusedAsset;
                if (asset.material != null)
                {
                    asset.material.hideFlags = HideFlags.DontUnloadUnusedAsset;
                }
                if (asset.atlasTextures != null)
                {
                    foreach (Texture2D tex in asset.atlasTextures)
                    {
                        if (tex != null)
                        {
                            tex.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        }
                    }
                }

                LimitLineHeight(asset);

                // Render the kana up front so the first screens do not stutter. Only one texture is allowed
                // until then: TextMeshPro adds new ones without end if there is a letter it cannot draw.
                asset.TryAddCharacters(Prewarm, out string missing);
                if (asset.characterTable.Count == 0)
                {
                    throw new InvalidDataException("None of the Japanese characters can be drawn with " + path);
                }
                asset.isMultiAtlasTexturesEnabled = true;
                if (Plugin.VerboseLog.Value && !string.IsNullOrEmpty(missing))
                {
                    Plugin.Log.LogInfo("Prewarm: characters missing from font: " + missing);
                }

                _font = asset;
                Plugin.Log.LogInfo($"Japanese font ready: {asset.name} (face '{asset.faceInfo.familyName}', {asset.characterTable.Count} glyphs prewarmed)");
                return true;
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogError("Could not create the Japanese font; Japanese text will use the game's fallback fonts.\n" + e);
                return false;
            }
        }

        private static bool HasHash(string path, string sha256)
        {
            using (SHA256 algorithm = SHA256.Create())
            using (FileStream file = File.OpenRead(path))
            {
                string hash = BitConverter.ToString(algorithm.ComputeHash(file)).Replace("-", string.Empty);
                return hash.Equals(sha256, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// The lines of the Japanese font are higher than those of the game's fonts, and a label that
        /// is lower than one line shows no text at all. Slightly lower lines fit into all of them.
        /// </summary>
        private static void LimitLineHeight(TMP_FontAsset asset)
        {
            FaceInfo face = asset.faceInfo;
            float excess = face.ascentLine - face.descentLine - MaximumLineHeight * face.pointSize;
            if (excess > 0f)
            {
                face.ascentLine -= excess / 2f;
                face.descentLine += excess / 2f;
                face.lineHeight = face.ascentLine - face.descentLine;
                asset.faceInfo = face;
            }
        }

        /// <summary>
        /// TMP creates the font material with the "Mobile/Distance Field" shader. If the
        /// game build stripped it, borrow the shader of an existing font material instead.
        /// </summary>
        private static void EnsureMobileSdfShader()
        {
            try
            {
                FieldInfo field = typeof(ShaderUtilities).GetField("k_ShaderRef_MobileSDF", BindingFlags.Static | BindingFlags.NonPublic);
                if (field == null || field.GetValue(null) as Shader != null)
                {
                    return;
                }
                Shader shader = Shader.Find("TextMeshPro/Mobile/Distance Field");
                if (shader == null)
                {
                    TMP_FontAsset def = TMP_Settings.defaultFontAsset;
                    shader = def != null && def.material != null ? def.material.shader : null;
                    if (shader == null)
                    {
                        foreach (TMP_FontAsset fa in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                        {
                            if (fa != null && fa.material != null && fa.material.shader != null)
                            {
                                shader = fa.material.shader;
                                break;
                            }
                        }
                    }
                    Plugin.Log.LogInfo("Mobile SDF shader not found; using " + (shader != null ? shader.name : "(none)"));
                }
                if (shader != null)
                {
                    field.SetValue(null, shader);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("Shader check failed: " + e.Message);
            }
        }

        private const string Prewarm =
            "ぁあぃいぅうぇえぉおかがきぎくぐけげこごさざしじすずせぜそぞただちぢっつづてでとどなにぬねのはばぱひびぴふぶぷへべぺほぼぽまみむめもゃやゅゆょよらりるれろゎわゐゑをんゔ" +
            "ァアィイゥウェエォオカガキギクグケゲコゴサザシジスズセゼソゾタダチヂッツヅテデトドナニヌネノハバパヒビピフブプヘベペホボポマミムメモャヤュユョヨラリルレロヮワヰヱヲンヴヵヶ" +
            "ー、。・「」『』（）！？：；～…―＋－×÷＝％＄＃＆＊＠０１２３４５６７８９" +
            "日本語人円年月時分秒病院患者医師看護師受付係清掃員研究室診察治療薬棟部屋入口出口設定開始終了保存読込選択確認取消";
    }
}
