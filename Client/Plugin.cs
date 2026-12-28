using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.Hideout;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.Events;

namespace HideoutFleaBuyer.Client
{
    [BepInPlugin("com.hideoutfleabuyer.client", "Hideout Flea Buyer", "1.1.0")]
    [BepInDependency("com.sptushonka.core")]
    public sealed class Plugin : BasePlugin
    {
        internal static ManualLogSource LogSource;

        public override void Load()
        {
            LogSource = Log;
            new RequirementsPanelPatch().Enable();
            Log.LogInfo("Hideout Flea Buyer loaded");
        }
    }

    /// <summary>Adds the button under the item list whenever a module's requirements are shown</summary>
    public sealed class RequirementsPanelPatch : ModulePatch
    {
        private const string ButtonName = "HideoutFleaBuyerButton";

        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.DeclaredMethod(typeof(RequirementsPanel), nameof(RequirementsPanel.ShowContents));
        }

        [PatchPostfix]
        public static void Postfix(RequirementsPanel __instance)
        {
            try
            {
                AddButton(__instance);
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError($"Could not add the button: {e}");
            }
        }

        private static void AddButton(RequirementsPanel panel)
        {
            var parent = panel._itemContainer.parent;
            var old = parent.Find(ButtonName);
            if (old != null)
                UnityEngine.Object.DestroyImmediate(old.gameObject);

            if (Buyer.Missing(panel).Count == 0)
                return;

            var screen = panel.GetComponentInParent<AreaScreenSubstrate>();
            var original = screen == null ? null : screen._currentLevelButton;
            if (original == null)
            {
                Plugin.LogSource.LogError("Could not find a hideout button to copy");
                return;
            }

            var clone = UnityEngine.Object.Instantiate(original.gameObject, parent, false);
            clone.name = ButtonName;
            clone.transform.SetSiblingIndex(panel._itemContainer.GetSiblingIndex() + 1);

            var button = clone.GetComponent<DefaultUIButton>();
            button.OnClick.RemoveAllListeners();
            button.OnClick.AddListener((UnityAction)(Action)(() => Buyer.Ask(panel, button)));
            button.SetRawText("BUY FROM FLEA", 20);
            button.Interactable = true;
            clone.SetActive(true);
        }
    }

    internal static class Buyer
    {
        private static bool _busy;

        /// <summary>What the player still lacks, without anything that has to be found in raid</summary>
        public static Dictionary<string, int> Missing(RequirementsPanel panel)
        {
            var missing = new Dictionary<string, int>();
            foreach (var item in Items(panel))
            {
                // The game does not accept containers with something in them
                var count = item.IntCount - (item.UserItemsCount - item._notEmptyCompoundItems);
                if (!item.IsSpawnedInSession && count > 0)
                    missing[item.TemplateId] = count;
            }

            return missing;
        }

        /// <summary>Asks the server for a price, then shows it with a confirm and a cancel button</summary>
        public static void Ask(RequirementsPanel panel, DefaultUIButton button)
        {
            if (_busy)
                return;

            try
            {
                var body = JsonSerializer.Serialize(new
                {
                    areaType = (int)panel.AreaData.Template.Type,
                    missing = Missing(panel)
                });

                using var reply = JsonDocument.Parse(RequestHandler.PostJson("/hideout-flea-buyer/plan", body));
                var message = reply.RootElement.GetProperty("message").GetString();
                if (!reply.RootElement.GetProperty("ok").GetBoolean())
                {
                    Warn(message);
                    return;
                }

                var session = panel.Session;
                Action restoreLabels = () => { };
                Action confirm = () =>
                {
                    restoreLabels();
                    _ = BuyAsync(session, message, panel, button);
                };
                Action cancel = () => restoreLabels();
                ItemUiContext.Instance.ShowMessageWindow(
                    reply.RootElement.GetProperty("question").GetString(), confirm, cancel, "BUY FROM FLEA");
                restoreLabels = LabelButtons(ItemUiContext.Instance._messageWindow);
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError($"Could not prepare the purchase: {e}");
                Warn("Could not prepare the purchase. See BepInEx/LogOutput.log.");
            }
        }

        /// <summary>The game shares this window between all its questions, so the old labels are put back afterwards</summary>
        private static Action LabelButtons(MessageWindow window)
        {
            var accept = window?.AcceptButton;
            var decline = window?.CancelButton;
            if (accept == null || decline == null)
                return () => { };

            var (acceptText, acceptSize) = (accept.HeaderText, accept.HeaderSize);
            var (declineText, declineSize) = (decline.HeaderText, decline.HeaderSize);
            accept.SetHeaderText("CONFIRM", acceptSize);
            decline.SetHeaderText("CANCEL", declineSize);
            return () =>
            {
                accept.SetHeaderText(acceptText, acceptSize);
                decline.SetHeaderText(declineText, declineSize);
            };
        }

        private static async Task BuyAsync(IEftSession session, string message, RequirementsPanel panel, DefaultUIButton button)
        {
            if (_busy)
                return;

            _busy = true;
            try
            {
                // Empty on purpose: the server mod puts the offers it planned into this request
                var result = await session.RagfairPurchaseOffers(new CommoditiesToPurchase()).AsManaged();
                if (result.Failed)
                {
                    Plugin.LogSource.LogError($"Purchase failed: {result.Error}");
                    Warn($"Purchase failed: {result.Error}");
                }
                else if (!RequestHandler.PostJson("/hideout-flea-buyer/used", "{}").Contains("true"))
                {
                    Plugin.LogSource.LogError("The purchase did not reach the server, or the price was over 5 minutes old");
                    Warn("Nothing was bought. Please try again.");
                }
                else
                {
                    Plugin.LogSource.LogInfo(message);
                    NotificationManager.DisplayMessageNotification(
                        message, ENotificationDurationType.Long, ENotificationIconType.RagFair);
                }

                Singleton<HideoutRepresentation>.Instance?.RecalculateAllRequirements();

                // The player may have closed the screen in the meantime
                if (panel != null && button != null)
                    button.Interactable = Missing(panel).Count > 0;
            }
            catch (Exception e)
            {
                Plugin.LogSource.LogError($"Purchase failed: {e}");
                Warn("Purchase failed. See BepInEx/LogOutput.log.");
            }
            finally
            {
                _busy = false;
            }
        }

        private static List<ItemRequirement> Items(RequirementsPanel panel)
        {
            var items = new List<ItemRequirement>();
            var all = panel.Info;
            for (var i = 0; all != null && i < all.Count; i++)
            {
                var item = all[i].TryCast<ItemRequirement>();
                if (item != null)
                    items.Add(item);
            }

            return items;
        }

        private static void Warn(string message)
        {
            NotificationManager.DisplayWarningNotification(message, ENotificationDurationType.Long);
        }
    }
}
