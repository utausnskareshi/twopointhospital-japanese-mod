using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using I2.Loc;
using TH20;
using TH20.UI;
using TMPro;

namespace TPHJapanese
{
    /// <summary>Harmony patches. Each one is applied separately so a game update that
    /// removes one method only disables that feature.</summary>
    internal static class Patches
    {
        private static AccessTools.FieldRef<PreferencesScreen, TMP_Dropdown> _languageDropdown;
        private static Harmony _harmony;
        private static bool _allApplied;

        /// <summary>
        /// Applies the patches that must be there before the game's own start-up code runs.
        ///
        /// Patching a method also runs the static initialiser of its class, and in one of those the
        /// game decides, for the whole session, which folder the saves are in. It must not do that
        /// before it knows the player's account, so all other patches wait for
        /// <see cref="ApplyRemaining"/>.
        /// </summary>
        internal static void ApplyFirst(Harmony harmony)
        {
            _harmony = harmony;
            Patch(() => AccessTools.Method(typeof(LocalizationManager), "AddSource"), postfix: nameof(AddSource_Postfix));
            Patch(() => AccessTools.Method(typeof(LocalizationManager), nameof(LocalizationManager.SetLanguageAndCode)), prefix: nameof(SetLanguageAndCode_Prefix));
            Patch(() => AccessTools.Method(typeof(Preferences.LanguagePreferences), nameof(Preferences.LanguagePreferences.Apply)), prefix: nameof(LanguagePreferencesApply_Prefix));
        }

        /// <summary>Applies all other patches once, when the game applies its preferences: it has just
        /// read them from the player's folder, so the account is known.</summary>
        private static void ApplyRemaining()
        {
            if (_allApplied)
            {
                return;
            }
            _allApplied = true;

            // The language menu comes first: without it, nobody could leave Japanese.
            Patch(() =>
            {
                _languageDropdown = AccessTools.FieldRefAccess<PreferencesScreen, TMP_Dropdown>("_languageDropdown");
                return AccessTools.Method(typeof(PreferencesScreen), "SetupLanguageTab");
            }, postfix: nameof(SetupLanguageTab_Postfix));
            Patch(() => AccessTools.Method(typeof(PreferencesScreen), "LanguageDropdownChanged"), prefix: nameof(LanguageDropdownChanged_Prefix));
            Patch(() => AccessTools.Method(typeof(PreferencesScreen), nameof(PreferencesScreen.Show)), postfix: nameof(Show_Postfix));

            Patch(() => AccessTools.Method(typeof(CharacterTraits), nameof(CharacterTraits.GetDescription)), postfix: nameof(TraitsDescription_Postfix));
            Patch(() => AccessTools.Method(typeof(CharacterTraits), nameof(CharacterTraits.GetShortName)), postfix: nameof(TraitsShortName_Postfix));
            Patch(() => AccessTools.Method(typeof(CharacterModifiersComponent), nameof(CharacterModifiersComponent.GetHUDString)), prefix: nameof(List_Prefix));
            Patch(() => AccessTools.Method(typeof(GameStringUtils), nameof(GameStringUtils.GetRequiredStaffText)), prefix: nameof(List_Prefix));
            Patch(() => AccessTools.Method(typeof(GameStringUtils), nameof(GameStringUtils.MakeStringFromList)), prefix: nameof(List_Prefix));
            Patch(() => AccessTools.Method(typeof(RewardUtils), nameof(RewardUtils.GetFullRewardString)), prefix: nameof(List_Prefix));
            Patch(() => AccessTools.Method(typeof(HospitalAwardsManager), nameof(HospitalAwardsManager.GetSuccessTextItems2)), postfix: nameof(AwardPrizes_Postfix));
            Patch(() => AccessTools.Method(typeof(HospitalPlotPrerequisitePlotBought), nameof(HospitalPlotPrerequisitePlotBought.Description)), postfix: nameof(RequiredPlots_Postfix));
            Patch(() => AccessTools.DeclaredMethod(typeof(Objective), nameof(Objective.GetTitleText)), postfix: nameof(ObjectiveTitle_Postfix));
            Patch(() => AccessTools.DeclaredMethod(typeof(StaffChallenge), nameof(StaffChallenge.GetTitleText)), postfix: nameof(ObjectiveTitle_Postfix));
            Patch(() => AccessTools.DeclaredMethod(typeof(StaffChallengeResignation), nameof(StaffChallengeResignation.GetTitleText)), postfix: nameof(ObjectiveTitle_Postfix));
            Patch(() => AccessTools.Method(typeof(InboxMenu), "RebuildMessages"), postfix: nameof(InboxRows_Postfix));
            Patch(() => AccessTools.Method(typeof(InboxMenu), nameof(InboxMenu.SelectInboxMessage), new[] { typeof(int) }), postfix: nameof(InboxTitle_Postfix));
            Patch(() => AccessTools.Method(typeof(InboxMenu), "SelectArchiveMessage"), postfix: nameof(InboxTitle_Postfix));
            Patch(() => AccessTools.Method(typeof(HoverMenuRoomItem), "Update"), transpiler: nameof(ItemName_Transpiler));
            // The list of items for sale: the game searches the names of the items themselves, so only
            // the text on the label may get the additional tags. The same goes for all other labels.
            KeepWordsIn(typeof(RibbonItemRow), nameof(RibbonItemRow.Setup), "_name");
            KeepWordsIn(typeof(ObjectiveRewardItem), nameof(ObjectiveRewardItem.Setup), "_name");
            KeepWordsIn(typeof(ObjectiveMenuItemChallengeVIP), nameof(ObjectiveMenuItemChallengeVIP.Initialise), "_titleText");
            KeepWordsIn(typeof(ObjectiveMenuItemCollaborative), "Refresh", "_objectiveTitle");
            KeepWordsIn(typeof(ResearchNetworkInteractionView), "Refresh", "_nodeTitleLabel");
            KeepWordsIn(typeof(OnlineChallengeView), nameof(OnlineChallengeView.SetupForOnlineChallenge), "_challengeNameLabel");
            KeepWordsIn(typeof(ChallengeRivalItem), nameof(ChallengeRivalItem.SetupForAI), "_rivalName");
            KeepWordsIn(typeof(NotificationMessageUI), nameof(NotificationMessageUI.Setup), "_titleText");
            KeepWordsIn(typeof(NotificationMenuListItem), "UpdateTooltipText", "_tooltipText");
            KeepWordsIn(typeof(AwardsTabEnvelopePanel), nameof(AwardsTabEnvelopePanel.SetLetterText), "_topPageText", "_bottomPageText");
            Patch(() => AccessTools.Method(typeof(TextMeshProUGUI), "OnEnable"), postfix: nameof(TextEnabled_Postfix));
            Patch(() => AccessTools.Method(typeof(Advisor), "OnCollaborativeAsyncFinished"), transpiler: nameof(EnglishNames_Transpiler));

            foreach (MethodBase method in CodeTexts.Load())
            {
                Patch(() => method, transpiler: nameof(CodeTexts_Transpiler));
            }
        }

        /// <summary>A game update can also make the search fail ("ambiguous match"), so it is a function.</summary>
        private static void Patch(Func<MethodBase> find, string prefix = null, string postfix = null, string transpiler = null)
        {
            string patch = prefix ?? postfix ?? transpiler;
            try
            {
                MethodBase target = find();
                if (target == null)
                {
                    Plugin.Log.LogWarning($"Target of {patch} not found; feature skipped.");
                    return;
                }
                _harmony.Patch(target,
                    prefix: prefix == null ? null : new HarmonyMethod(typeof(Patches), prefix),
                    postfix: postfix == null ? null : new HarmonyMethod(typeof(Patches), postfix),
                    transpiler: transpiler == null ? null : new HarmonyMethod(typeof(Patches), transpiler));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{patch} is not available: {e}");
            }
        }

        // ---- I2 Localization ---------------------------------------------------------

        private static void AddSource_Postfix(LanguageSourceData Source)
        {
            I2Injector.Inject(Source);
        }

        private static void SetLanguageAndCode_Prefix(string LanguageCode)
        {
            try
            {
                JapaneseFont.SetActive(string.Equals(LanguageCode, I2Injector.JapaneseCode, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Font switch failed: " + e);
            }
        }

        // ---- Punctuation the game adds in code ---------------------------------------

        /// <summary>The game ends every line of the trait list with an English full stop.</summary>
        private static void TraitsDescription_Postfix(ref string __result)
        {
            if (JapaneseMode.Selected && __result != null)
            {
                __result = __result.Replace(".\n", "\n");
            }
        }

        private static void TraitsShortName_Postfix(ref string __result)
        {
            if (JapaneseMode.Selected && __result != null)
            {
                __result = __result.Replace(", ", "、");
            }
        }

        /// <summary>Lists of names, for example the moods of a patient or the staff a room needs.</summary>
        private static void List_Prefix(ref string delimiter)
        {
            if (JapaneseMode.Selected && (delimiter == ", " || delimiter == ","))
            {
                delimiter = "、";
            }
        }

        private static void AwardPrizes_Postfix(ref string textLowerPage2)
        {
            if (JapaneseMode.Selected && textLowerPage2 != null)
            {
                textLowerPage2 = textLowerPage2.Replace(", ", "、");
            }
        }

        /// <summary>"A or B": Japanese has no spaces between the words.</summary>
        private static void RequiredPlots_Postfix(ref string __result)
        {
            if (JapaneseMode.Selected && __result != null)
            {
                __result = __result.Replace(" ", string.Empty);
            }
        }

        // ---- Line breaks ------------------------------------------------------------------

        /// <summary>The labels for names and titles, by the class of their menu.</summary>
        private static readonly Dictionary<Type, FieldInfo[]> NameLabelsOf = new Dictionary<Type, FieldInfo[]>();

        /// <summary>Keeps the words together in some labels of a menu, whenever the method has filled them.</summary>
        private static void KeepWordsIn(Type menu, string method, params string[] labels)
        {
            Patch(() =>
            {
                NameLabelsOf[menu] = labels.Select(label => AccessTools.Field(menu, label)).Where(field => field != null).ToArray();
                return AccessTools.DeclaredMethod(menu, method);
            }, postfix: nameof(KeepWords_Postfix));
        }

        private static void KeepWords_Postfix(object __instance, MethodBase __originalMethod)
        {
            try
            {
                foreach (FieldInfo label in NameLabelsOf[__originalMethod.DeclaringType])
                {
                    KeepWords((TMP_Text)label.GetValue(__instance));
                }
            }
            catch (Exception e)
            {
                LogLineBreaksError(e);
            }
        }

        private static void InboxRows_Postfix(List<InboxMessageRow> ____rows)
        {
            try
            {
                foreach (InboxMessageRow row in ____rows)
                {
                    KeepWords(row.MessageTitleText);
                }
            }
            catch (Exception e)
            {
                LogLineBreaksError(e);
            }
        }

        private static void InboxTitle_Postfix(InboxMenuData ____data)
        {
            try
            {
                KeepWords(____data.MessageTitleText);
            }
            catch (Exception e)
            {
                LogLineBreaksError(e);
            }
        }

        /// <summary>The titles in the list of objectives. The game uses them for these labels only.</summary>
        private static void ObjectiveTitle_Postfix(ref string __result)
        {
            __result = WordsKept(__result);
        }

        /// <summary>The small menu at the mouse pointer sets the name of the item in every frame, so it
        /// gets the text with the tags at once. Changing the label afterwards would redraw it each time.</summary>
        private static IEnumerable<CodeInstruction> ItemName_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo name = AccessTools.PropertyGetter(typeof(RoomItem), nameof(RoomItem.LocalisedName));
            foreach (CodeInstruction instruction in instructions)
            {
                yield return instruction;
                if (name != null && name.Equals(instruction.operand))
                {
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Patches), nameof(ItemName)));
                }
            }
        }

        private static string _item;
        private static string _itemWordsKept;

        private static string ItemName(string name)
        {
            if (!JapaneseMode.Selected)
            {
                return name;
            }
            if (name != _item)
            {
                _itemWordsKept = WordsKept(name);
                _item = name;
            }
            return _itemWordsKept;
        }

        private static void KeepWords(TMP_Text label)
        {
            if (label != null)
            {
                label.text = WordsKept(label.text);
            }
        }

        private static string WordsKept(string text)
        {
            try
            {
                return JapaneseMode.Selected ? LineBreaks.KeepWords(text) : text;
            }
            catch (Exception e)
            {
                LogLineBreaksError(e);
                return text;
            }
        }

        private static bool _lineBreaksErrorLogged;

        /// <summary>The menus have to work without the better line breaks as well.</summary>
        private static void LogLineBreaksError(Exception e)
        {
            if (!_lineBreaksErrorLogged)
            {
                _lineBreaksErrorLogged = true;
                Plugin.Log.LogError("Could not improve the line breaks of a label: " + e);
            }
        }

        // ---- Texts and labels outside the game's localisation data ----------------------

        private static void TextEnabled_Postfix(TextMeshProUGUI __instance)
        {
            string name = __instance.name;
            MenuLabels.OnEnabled(__instance, name);
            NameLabels.OnEnabled(__instance, name);
        }

        /// <summary>Changes the labels that are on the screen while the language is switched.</summary>
        private static void RefreshLabels()
        {
            foreach (TextMeshProUGUI label in UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>())
            {
                TextEnabled_Postfix(label);
            }
        }

        /// <summary>The message about a finished superbug project contains the English name of the
        /// project in every language: the game formats the name itself instead of its translation.</summary>
        private static IEnumerable<CodeInstruction> EnglishNames_Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Box && typeof(LocalisedString).Equals(instruction.operand))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(Patches), nameof(TranslatedName));
                }
                yield return instruction;
            }
        }

        private static object TranslatedName(LocalisedString name)
        {
            return JapaneseMode.Selected ? name.Translation : (object)name;
        }

        private static IEnumerable<CodeInstruction> CodeTexts_Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            return CodeTexts.Translate(instructions, __originalMethod);
        }

        // ---- Game preferences --------------------------------------------------------

        /// <summary>While Japanese is selected, applying the language preferences switches
        /// to Japanese instead of the language stored in the game's preferences.</summary>
        private static bool LanguagePreferencesApply_Prefix()
        {
            if (Plugin.Disabled)
            {
                return true;
            }
            try
            {
                ApplyRemaining();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Some features of the patch are not available: " + e);
            }
            if (!JapaneseMode.Selected)
            {
                return true;
            }
            try
            {
                JapaneseMode.Activate();
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not switch to Japanese: " + e);
                return true;
            }
        }

        private static void SetupLanguageTab_Postfix(PreferencesScreen __instance)
        {
            try
            {
                TMP_Dropdown dropdown = _languageDropdown(__instance);
                if (dropdown == null)
                {
                    return;
                }
                bool present = false;
                foreach (TMP_Dropdown.OptionData o in dropdown.options)
                {
                    if (o.text == I2Injector.MenuTerm)
                    {
                        present = true;
                        break;
                    }
                }
                if (!present)
                {
                    dropdown.options.Add(new TMP_Dropdown.OptionData(I2Injector.MenuTerm));
                }

                // LocalizeDropdown remembers the option terms the first time it is enabled.
                LocalizeDropdown localize = dropdown.GetComponent<LocalizeDropdown>();
                if (localize != null && localize._Terms.Count > 0 && !localize._Terms.Contains(I2Injector.MenuTerm))
                {
                    localize._Terms.Add(I2Injector.MenuTerm);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not add Japanese to the language menu: " + e);
            }
        }

        /// <summary>The game must never see the index of Japanese: it would save it as its language.</summary>
        private static bool LanguageDropdownChanged_Prefix(int value)
        {
            bool isJapanese = value == JapaneseMode.DropdownIndex;
            try
            {
                // Any other language: leave Japanese mode and let the game apply its language.
                JapaneseMode.Selected = isJapanese;
                if (isJapanese)
                {
                    JapaneseMode.Activate();
                }
                RefreshLabels();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Language selection failed: " + e);
            }
            return !isJapanese;
        }

        private static void Show_Postfix(PreferencesScreen __instance)
        {
            try
            {
                if (JapaneseMode.Selected)
                {
                    TMP_Dropdown dropdown = _languageDropdown(__instance);
                    if (dropdown != null && dropdown.options.Count > JapaneseMode.DropdownIndex)
                    {
                        dropdown.SetValueWithoutNotify(JapaneseMode.DropdownIndex);
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Could not show Japanese in the language menu: " + e);
            }
        }
    }
}
